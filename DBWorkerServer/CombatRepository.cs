using System.Data.Common;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using SharedObservability;
using SharedPersistence;
using SharedProtocol;

namespace DBWorkerServer;

/// <summary>
/// 전투·성장 수치의 원본(Master DB의 ClassStat·LevelExp·NpcType·NpcDrop)을 읽고,
/// NPC 처치 보상을 한 트랜잭션으로 반영한다.
/// 보상이 한 트랜잭션인 이유는 경험치·레벨·골드·아이템이 따로 커밋되면 중간 실패가 곧 아이템 복사·경험치 유실이기 때문이다.
/// </summary>
public sealed class CombatRepository(IRelationalConnectionFactory connections, IDatabaseDialect dialect, DbWorkerOptions options, QuestRepository quests, RankingService? ranking = null, ILogger<CombatRepository>? logger = null, DbWorkerMetrics? metrics = null, GameLogWriter? gameLog = null)
{
    private const string RepositoryName = "combat";
    private readonly ILogger _logger = logger ?? NullLogger<CombatRepository>.Instance;
    private readonly DbWorkerMetrics _metrics = metrics ?? new DbWorkerMetrics();

    // PostgreSQL은 인용하지 않은 식별자를 소문자로 접으므로 SQL에 나오는 모든 식별자를 여기에 등록해야 한다.
    private static readonly string[] SqlIdentifiers =
    [
        "LeaseExpiresAtUnixMs", "CompletedAtUnixMs", "AttackCooldownMs", "CharacterEquipment", "LearnedAtUnixMs",
        "CharacterRuntime", "CharacterItemId", "OperationReceipt", "CharacterSkill", "CharacterItem", "RequiredLevel",
        "ResponseJson", "AttackRange", "PayloadHash", "CharacterId", "GoldReward", "RespawnMs", "ExpReward",
        "SkillLevel", "MoveSpeed", "OwnerEpoch", "NpcTypeId", "ClassStat", "ClassCode", "Operation", "Character",
        "RequestId", "LevelExp", "MaxStack", "ItemCode", "Permille", "Quantity", "IsDelete", "NeedExp", "Defence",
        "NpcType", "NpcDrop", "SkillId", "OwnerId", "Enabled", "Status", "Attack", "MaxHp", "Level", "Skill",
        "Item", "Code", "Name", "Gold", "Slot", "Exp"
    ];

    /// <summary>밸런스 표 전체를 그대로 읽어 온다. Field·NPC가 시작할 때 한 번 부른다.</summary>
    public async Task<CharacterServiceResponse<CombatCatalogData>> CatalogAsync(CancellationToken token)
    {
        try
        {
            await using var connection = await connections.OpenReadAsync("Master", token);
            var data = new CombatCatalogData();
            await ReadAsync(connection, null,
                "SELECT ClassCode,Level,MaxHp,Attack,Defence,MoveSpeed,AttackRange,AttackCooldownMs FROM ClassStat ORDER BY ClassCode,Level", token,
                reader => data.ClassStats.Add(new ClassStatData
                {
                    ClassCode = Convert.ToByte(reader.GetValue(0)),
                    Level = Convert.ToInt32(reader.GetValue(1)),
                    MaxHp = Convert.ToInt32(reader.GetValue(2)),
                    Attack = Convert.ToInt32(reader.GetValue(3)),
                    Defence = Convert.ToInt32(reader.GetValue(4)),
                    MoveSpeed = Convert.ToSingle(reader.GetValue(5)),
                    AttackRange = Convert.ToSingle(reader.GetValue(6)),
                    AttackCooldownMs = Convert.ToInt32(reader.GetValue(7)),
                }));
            await ReadAsync(connection, null, "SELECT Level,NeedExp FROM LevelExp ORDER BY Level", token,
                reader => data.LevelExps.Add(new LevelExpData { Level = Convert.ToInt32(reader.GetValue(0)), NeedExp = Convert.ToInt64(reader.GetValue(1)) }));
            await ReadAsync(connection, null,
                "SELECT NpcTypeId,Name,MaxHp,Attack,Defence,ExpReward,GoldReward,RespawnMs,AttackCooldownMs FROM NpcType ORDER BY NpcTypeId", token,
                reader => data.NpcTypes.Add(new NpcTypeData
                {
                    NpcTypeId = Convert.ToInt32(reader.GetValue(0)),
                    Name = reader.GetString(1),
                    MaxHp = Convert.ToInt32(reader.GetValue(2)),
                    Attack = Convert.ToInt32(reader.GetValue(3)),
                    Defence = Convert.ToInt32(reader.GetValue(4)),
                    ExpReward = Convert.ToInt32(reader.GetValue(5)),
                    GoldReward = Convert.ToInt32(reader.GetValue(6)),
                    RespawnMs = Convert.ToInt32(reader.GetValue(7)),
                    AttackCooldownMs = Convert.ToInt32(reader.GetValue(8)),
                }));
            await ReadAsync(connection, null, "SELECT NpcTypeId,ItemCode,Permille FROM NpcDrop ORDER BY NpcTypeId,ItemCode", token,
                reader => data.Drops.Add(new DropEntryData { NpcTypeId = Convert.ToInt32(reader.GetValue(0)), ItemCode = Convert.ToInt32(reader.GetValue(1)), Permille = Convert.ToInt32(reader.GetValue(2)) }));
            return Ok(data);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception exception) { return FailFromDatabase<CombatCatalogData>(exception, nameof(CatalogAsync)); }
    }

    public Task<CharacterServiceResponse<CombatRewardData>> RewardAsync(CombatRewardRequest request, CancellationToken token)
        => RetryDatabaseFailureAsync(() => RewardAttemptAsync(request, token), token);

    private async Task<CharacterServiceResponse<CombatRewardData>> RewardAttemptAsync(CombatRewardRequest request, CancellationToken token)
    {
        if (!ValidRequestId(request.RequestId) || request.CharacterId <= 0 || !ValidOwner(request.OwnerId) || request.OwnerEpoch <= 0
            || request.Exp < 0 || request.Gold < 0 || request.ItemCodes.Count > CombatRewardRequest.MaxItemCodes
            || request.PartyMemberIds.Count > 8 || request.PartyMemberIds.Contains(request.CharacterId)
            || request.PartyMemberIds.Distinct().Count() != request.PartyMemberIds.Count)
            return Fail<CombatRewardData>(CharacterServiceResult.InvalidRequest, request.RequestId);
        try
        {
            using var writeLease = await DatabaseWriteGate.EnterAsync(dialect.Provider, token);
            // 레벨 곡선·아이템 정의·스킬 정의는 Master DB의 정적 자료다. Game 트랜잭션 밖에서 먼저 읽는다.
            var levels = await LevelCurveAsync(token);
            var stacks = await StackLimitsAsync(token);
            var skills = await ClassSkillsAsync(request.ClassCode, token);
            // 퀘스트 정의도 Master DB의 정적 자료다. 진행도 갱신은 아래 Game 트랜잭션 안에서 함께 한다.
            var questDefinitions = request.NpcTypeId > 0 ? await quests.DefinitionsAsync(token) : [];

            await using var connection = await connections.OpenAsync("Game", token);
            await using var transaction = await dialect.BeginWriteTransactionAsync(connection, token);
            var payloadHash = Hash(request);
            var existing = await ReceiptAsync<CombatRewardData>(connection, transaction, request.RequestId, "combat-reward", payloadHash, token);
            if (existing is not null) return existing;
            if (!await ReserveReceiptAsync(connection, transaction, request.RequestId, "combat-reward", payloadHash, token))
            { await transaction.RollbackAsync(token); return Fail<CombatRewardData>(CharacterServiceResult.DatabaseFailure, request.RequestId); }

            var now = await dialect.GetDatabaseUnixMillisecondsAsync(connection, transaction, token);
            var progress = await ProgressAsync(connection, transaction, request, now, token);
            if (progress is null)
            {
                await transaction.RollbackAsync(token);
                return Fail<CombatRewardData>(CharacterServiceResult.OwnershipMismatch, request.RequestId);
            }

            var (level, exp, gold) = progress.Value;
            // 파티가 있으면 경험치를 인원수로 나눈다. 나머지는 처치자가 갖는다.
            // 골드와 아이템은 나누지 않는다 — 아이템을 나누면 그 자리가 곧 복사 버그의 통로가 된다.
            var share = request.PartyMemberIds.Count == 0 ? request.Exp : request.Exp / (request.PartyMemberIds.Count + 1);
            var ownExp = request.Exp - share * request.PartyMemberIds.Count;
            exp += ownExp;
            if (!GoldMath.TryAdd(gold, request.Gold, out gold))
            { await transaction.RollbackAsync(token); return Fail<CombatRewardData>(CharacterServiceResult.InvalidRequest, request.RequestId); }
            var startLevel = level;
            // 경험치가 여러 레벨을 한 번에 넘길 수 있으므로 더 이상 넘지 못할 때까지 반복한다.
            while (levels.TryGetValue(level, out var need) && need > 0 && exp >= need) { exp -= need; level++; }

            await ExecuteAsync(connection, transaction, "UPDATE Character SET Exp=@exp,Level=@level,Gold=@gold WHERE CharacterId=@id", token,
                ("@exp", exp), ("@level", level), ("@gold", gold), ("@id", request.CharacterId));

            // 파티원 몫도 같은 트랜잭션 안에서 반영한다. 따로 커밋하면 중간 실패가 곧 경험치 유실이다.
            var partyRewards = new List<PartyRewardData>();
            foreach (var memberId in request.PartyMemberIds)
            {
                if (share <= 0) break;
                var member = await MemberProgressAsync(connection, transaction, memberId, token);
                if (member is null) continue;
                var (memberLevel, memberExp) = member.Value;
                var memberStartLevel = memberLevel;
                memberExp += share;
                while (levels.TryGetValue(memberLevel, out var need) && need > 0 && memberExp >= need) { memberExp -= need; memberLevel++; }
                await ExecuteAsync(connection, transaction, "UPDATE Character SET Exp=@exp,Level=@level WHERE CharacterId=@id", token,
                    ("@exp", memberExp), ("@level", memberLevel), ("@id", memberId));
                partyRewards.Add(new PartyRewardData
                {
                    CharacterId = memberId,
                    Level = memberLevel,
                    Exp = memberExp,
                    NeedExp = levels.TryGetValue(memberLevel, out var memberNeed) ? memberNeed : 0,
                    LeveledUp = memberLevel > memberStartLevel,
                });
            }

            var granted = new List<int>();
            var inventoryFull = false;
            var owned = await InventoryCountAsync(connection, transaction, request.CharacterId, token);
            foreach (var code in request.ItemCodes)
            {
                if (!stacks.TryGetValue(code, out var maxStack)) continue;
                if (await TryStackAsync(connection, transaction, request.CharacterId, code, maxStack, token)) { granted.Add(code); continue; }
                if (owned >= options.InventoryCapacity) { inventoryFull = true; continue; }
                await ExecuteAsync(connection, transaction, "INSERT INTO CharacterItem (CharacterId,Code,Quantity) VALUES (@id,@code,1)", token,
                    ("@id", request.CharacterId), ("@code", code));
                owned++;
                granted.Add(code);
            }

            // 퀘스트 진행도를 같은 트랜잭션에서 올린다. 이미 열려 있는 트랜잭션이라 왕복이 늘지 않는다.
            if (request.NpcTypeId > 0)
                await quests.AdvanceKillProgressAsync(connection, transaction, request.CharacterId, request.NpcTypeId, questDefinitions, token);

            // 레벨업으로 새로 조건을 만족한 스킬은 그 자리에서 습득한다. 이미 배운 스킬은 PRIMARY KEY가 막는다.
            var learned = new List<int>();
            foreach (var skill in skills.Where(skill => skill.RequiredLevel > startLevel && skill.RequiredLevel <= level))
            {
                await ExecuteAsync(connection, transaction,
                    "INSERT INTO CharacterSkill (CharacterId,SkillId,SkillLevel,LearnedAtUnixMs) SELECT @id,@skill,1,@now WHERE NOT EXISTS (SELECT 1 FROM CharacterSkill WHERE CharacterId=@id AND SkillId=@skill)", token,
                    ("@id", request.CharacterId), ("@skill", skill.SkillId), ("@now", now));
                learned.Add(skill.SkillId);
            }

            var response = Ok(new CombatRewardData
            {
                Level = level,
                Exp = exp,
                NeedExp = levels.TryGetValue(level, out var nextNeed) ? nextNeed : 0,
                Gold = gold,
                LeveledUp = level > startLevel,
                GrantedItemCodes = granted,
                InventoryFull = inventoryFull,
                LearnedSkillIds = learned,
                PartyRewards = partyRewards,
            }, request.RequestId);
            await CompleteReceiptAsync(connection, transaction, request.RequestId, response, token);
            await transaction.CommitAsync(token);
            // 로그와 랭킹은 커밋이 끝난 뒤에만 건드린다. 롤백된 트랜잭션의 보상이 남으면 정산과 순위가 어긋난다.
            LogReward(request, response.Data!, startLevel, now);
            ranking?.Record(request.CharacterId, level, killDelta: 1);
            foreach (var member in partyRewards) ranking?.Record(member.CharacterId, member.Level, killDelta: 0);
            return response;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception exception) { return FailFromDatabase<CombatRewardData>(exception, nameof(RewardAsync), request.RequestId); }
    }

    public Task<CharacterServiceResponse<object>> DiscardAsync(ItemDiscardRequest request, CancellationToken token)
        => RetryDatabaseFailureAsync(() => DiscardAttemptAsync(request, token), token);

    private async Task<CharacterServiceResponse<object>> DiscardAttemptAsync(ItemDiscardRequest request, CancellationToken token)
    {
        if (!ValidRequestId(request.CommandId) || request.CharacterId <= 0 || !ValidOwner(request.OwnerId)
            || request.OwnerEpoch <= 0 || request.CharacterItemId <= 0)
            return Fail<object>(CharacterServiceResult.InvalidRequest, request.CommandId);
        try
        {
            using var writeLease = await DatabaseWriteGate.EnterAsync(dialect.Provider, token);
            await using var connection = await connections.OpenAsync("Game", token);
            await using var transaction = await dialect.BeginWriteTransactionAsync(connection, token);
            var payloadHash = Hash(request);
            var existing = await ReceiptAsync<object>(connection, transaction, request.CommandId, "item-discard", payloadHash, token);
            if (existing is not null) return existing;
            if (!await ReserveReceiptAsync(connection, transaction, request.CommandId, "item-discard", payloadHash, token))
            { await transaction.RollbackAsync(token); return Fail<object>(CharacterServiceResult.DatabaseFailure, request.CommandId); }

            var now = await dialect.GetDatabaseUnixMillisecondsAsync(connection, transaction, token);
            if (await ScalarAsync(connection, transaction,
                    "SELECT CharacterId FROM CharacterRuntime WHERE CharacterId=@id AND OwnerId=@owner AND OwnerEpoch=@epoch AND LeaseExpiresAtUnixMs>=@now", token,
                    ("@id", request.CharacterId), ("@owner", request.OwnerId), ("@epoch", request.OwnerEpoch), ("@now", now)) is null)
            { await transaction.RollbackAsync(token); return Fail<object>(CharacterServiceResult.OwnershipMismatch, request.CommandId); }

            // 장착 중인 아이템은 버릴 수 없다. 먼저 벗어야 한다.
            if (await ScalarAsync(connection, transaction,
                    "SELECT Slot FROM CharacterEquipment WHERE CharacterId=@id AND CharacterItemId=@item", token,
                    ("@id", request.CharacterId), ("@item", request.CharacterItemId)) is not null)
            { await transaction.RollbackAsync(token); return Fail<object>(CharacterServiceResult.InvalidRequest, request.CommandId); }

            int itemCode;
            int quantity;
            await using (var item = Command(connection, transaction,
                "SELECT Code,Quantity FROM CharacterItem WHERE CharacterItemId=@item AND CharacterId=@id AND Status=0"))
            {
                Add(item, "@item", request.CharacterItemId);
                Add(item, "@id", request.CharacterId);
                await using var reader = await item.ExecuteReaderAsync(token);
                if (!await reader.ReadAsync(token))
                { await transaction.RollbackAsync(token); return Fail<object>(CharacterServiceResult.NotFound, request.CommandId); }
                itemCode = Convert.ToInt32(reader.GetValue(0));
                quantity = Convert.ToInt32(reader.GetValue(1));
            }

            // Status=2가 "버렸음"이다. 삭제하지 않는 이유는 장비 이력·수치 추적을 남기기 위해서다.
            var rows = await ExecuteAsync(connection, transaction,
                "UPDATE CharacterItem SET Status=2 WHERE CharacterItemId=@item AND CharacterId=@id AND Status=0", token,
                ("@item", request.CharacterItemId), ("@id", request.CharacterId));
            if (rows != 1) { await transaction.RollbackAsync(token); return Fail<object>(CharacterServiceResult.NotFound, request.CommandId); }

            var response = Ok<object>(new(), request.CommandId);
            await CompleteReceiptAsync(connection, transaction, request.CommandId, response, token);
            await transaction.CommitAsync(token);
            gameLog?.Enqueue(new GameEventRecord
            {
                EventType = GameEventType.ItemLoss, OccurredAtUnixMs = now, WorldId = options.WorldId,
                CharacterId = request.CharacterId, IntA = itemCode, IntB = quantity, Detail = "discard",
            });
            return response;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception exception) { return FailFromDatabase<object>(exception, nameof(DiscardAsync), request.CommandId); }
    }

    /// <summary>파티원의 현재 레벨·경험치. 지워진 캐릭터면 null이다. lease는 보지 않는다 — 이 캐릭터의 주인은 다른 Field일 수 있다.</summary>
    private async Task<(int Level, long Exp)?> MemberProgressAsync(DbConnection connection, DbTransaction transaction, long characterId, CancellationToken token)
    {
        await using var command = Command(connection, transaction, "SELECT Level,Exp FROM Character WHERE CharacterId=@id AND IsDelete=0"
            + (dialect.Provider == DatabaseProvider.Sqlite ? string.Empty : " FOR UPDATE"));
        Add(command, "@id", characterId);
        await using var reader = await command.ExecuteReaderAsync(token);
        if (!await reader.ReadAsync(token)) return null;
        return (Convert.ToInt32(reader.GetValue(0)), Convert.ToInt64(reader.GetValue(1)));
    }

    /// <summary>
    /// 커밋된 보상을 BI 로그로 남긴다. 여기서 남기는 것은 DBWorker만 확실히 아는 사실 —
    /// 실제로 오른 레벨, 실제로 들어간 아이템, 변동 뒤 잔액 — 뿐이다.
    /// NPC 종류·스킬처럼 Field만 아는 것은 Field가 따로 보낸다.
    /// </summary>
    private void LogReward(CombatRewardRequest request, CombatRewardData data, int startLevel, long now)
    {
        if (gameLog is null) return;
        var records = new List<GameEventRecord>();
        for (var level = startLevel + 1; level <= data.Level; level++)
            records.Add(Event(GameEventType.LevelUp, now, request.CharacterId, level));
        foreach (var member in data.PartyRewards.Where(member => member.LeveledUp))
            records.Add(Event(GameEventType.LevelUp, now, member.CharacterId, member.Level, 0, 0, "party"));
        foreach (var code in data.GrantedItemCodes)
            records.Add(Event(GameEventType.ItemGain, now, request.CharacterId, code, 1, 0, "npc_drop"));
        if (request.Gold > 0)
            records.Add(Event(GameEventType.CurrencyChange, now, request.CharacterId, request.Gold, data.Gold, 0, "npc_kill"));
        if (records.Count > 0) gameLog.Enqueue(records);
    }

    private GameEventRecord Event(string type, long now, long characterId, long a, long b = 0, long c = 0, string detail = "")
        => new()
        {
            EventType = type, OccurredAtUnixMs = now, WorldId = options.WorldId,
            CharacterId = characterId, IntA = a, IntB = b, IntC = c, Detail = detail,
        };

    /// <summary>lease를 쥔 소유자에게만 현재 레벨·경험치·골드를 돌려준다. 아니면 null이다.</summary>
    private async Task<(int Level, long Exp, long Gold)?> ProgressAsync(DbConnection connection, DbTransaction transaction, CombatRewardRequest request, long now, CancellationToken token)
    {
        await using var command = Command(connection, transaction,
            "SELECT Character.Level,Character.Exp,Character.Gold FROM Character JOIN CharacterRuntime ON Character.CharacterId=CharacterRuntime.CharacterId"
            + " WHERE Character.CharacterId=@id AND Character.IsDelete=0 AND CharacterRuntime.OwnerId=@owner AND CharacterRuntime.OwnerEpoch=@epoch AND CharacterRuntime.LeaseExpiresAtUnixMs>=@now"
            // 잠금 읽기다. 읽은 경험치·골드에 더해 절대값으로 쓰므로, 격리 수준에 기대지 않고 읽은 뒤 쓰기 전까지 아무도 바꾸지 못하게 한다.
            + (dialect.Provider == DatabaseProvider.Sqlite ? string.Empty : " FOR UPDATE"));
        Add(command, "@id", request.CharacterId); Add(command, "@owner", request.OwnerId);
        Add(command, "@epoch", request.OwnerEpoch); Add(command, "@now", now);
        await using var reader = await command.ExecuteReaderAsync(token);
        if (!await reader.ReadAsync(token)) return null;
        return (Convert.ToInt32(reader.GetValue(0)), Convert.ToInt64(reader.GetValue(1)), Convert.ToInt64(reader.GetValue(2)));
    }

    /// <summary>
    /// 스택 가능한 아이템이면 여유 있는 칸을 하나 채운다. 채웠으면 true다.
    /// 하위 질의를 파생 테이블로 한 번 감싸는 이유는 MySQL이 갱신 중인 표를 그대로 다시 읽는 것을 막기 때문이다(ERROR 1093).
    /// </summary>
    private async Task<bool> TryStackAsync(DbConnection connection, DbTransaction transaction, long characterId, int code, int maxStack, CancellationToken token)
        => maxStack > 1 && await ExecuteAsync(connection, transaction,
            "UPDATE CharacterItem SET Quantity=Quantity+1 WHERE CharacterItemId=(SELECT picked FROM (SELECT CharacterItemId AS picked FROM CharacterItem WHERE CharacterId=@id AND Code=@code AND Status=0 AND Quantity<@max ORDER BY CharacterItemId LIMIT 1) AS pick)",
            token, ("@id", characterId), ("@code", code), ("@max", maxStack)) == 1;

    private async Task<int> InventoryCountAsync(DbConnection connection, DbTransaction transaction, long characterId, CancellationToken token)
        => Convert.ToInt32(await ScalarAsync(connection, transaction, "SELECT COUNT(*) FROM CharacterItem WHERE CharacterId=@id AND Status=0", token, ("@id", characterId)));

    private async Task<Dictionary<int, long>> LevelCurveAsync(CancellationToken token)
    {
        await using var connection = await connections.OpenReadAsync("Master", token);
        var levels = new Dictionary<int, long>();
        await ReadAsync(connection, null, "SELECT Level,NeedExp FROM LevelExp", token,
            reader => levels[Convert.ToInt32(reader.GetValue(0))] = Convert.ToInt64(reader.GetValue(1)));
        return levels;
    }

    private async Task<Dictionary<int, int>> StackLimitsAsync(CancellationToken token)
    {
        await using var connection = await connections.OpenReadAsync("Master", token);
        var stacks = new Dictionary<int, int>();
        await ReadAsync(connection, null, "SELECT Code,MaxStack FROM Item", token,
            reader => stacks[Convert.ToInt32(reader.GetValue(0))] = Convert.ToInt32(reader.GetValue(1)));
        return stacks;
    }

    private async Task<List<(int SkillId, int RequiredLevel)>> ClassSkillsAsync(byte classCode, CancellationToken token)
    {
        await using var connection = await connections.OpenReadAsync("Master", token);
        var skills = new List<(int, int)>();
        await ReadAsync(connection, null, "SELECT SkillId,RequiredLevel FROM Skill WHERE Enabled=1 AND (ClassCode=@class OR ClassCode=255) ORDER BY SkillId", token,
            reader => skills.Add((Convert.ToInt32(reader.GetValue(0)), Convert.ToInt32(reader.GetValue(1)))), ("@class", (int)classCode));
        return skills;
    }

    private async Task<CharacterServiceResponse<T>?> ReceiptAsync<T>(DbConnection c, DbTransaction t, string id, string operation, string hash, CancellationToken token)
    {
        await using var command = Command(c, t, "SELECT Operation,PayloadHash,ResponseJson FROM OperationReceipt WHERE RequestId=@id");
        Add(command, "@id", id);
        await using var reader = await command.ExecuteReaderAsync(token);
        if (!await reader.ReadAsync(token)) return null;
        if (reader.GetString(0) != operation || reader.GetString(1) != hash) return Fail<T>(CharacterServiceResult.RequestConflict, id);
        return JsonSerializer.Deserialize<CharacterServiceResponse<T>>(reader.GetString(2));
    }

    private async Task<bool> ReserveReceiptAsync(DbConnection c, DbTransaction t, string id, string operation, string hash, CancellationToken token)
    {
        try
        {
            await ExecuteAsync(c, t, "INSERT INTO OperationReceipt (RequestId,Operation,PayloadHash,ResponseJson,CompletedAtUnixMs) VALUES (@id,@operation,@hash,'',0)", token,
                ("@id", id), ("@operation", operation), ("@hash", hash));
            return true;
        }
        catch (Exception exception) when (dialect.Classify(exception) == DatabaseErrorKind.DuplicateKey)
        {
            _logger.LogWarning(exception, "[CombatRepository.ReserveReceipt] Same RequestId is already in progress. Operation: {Operation} RequestId: {RequestId}", operation, id);
            return false;
        }
    }

    private Task CompleteReceiptAsync<T>(DbConnection c, DbTransaction t, string id, CharacterServiceResponse<T> response, CancellationToken token)
        => ExecuteAsync(c, t, "UPDATE OperationReceipt SET ResponseJson=@json,CompletedAtUnixMs=@time WHERE RequestId=@id", token,
            ("@id", id), ("@json", JsonSerializer.Serialize(response)), ("@time", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()));

    private async Task ReadAsync(DbConnection c, DbTransaction? t, string sql, CancellationToken token, Action<DbDataReader> read, params (string, object)[] parameters)
    {
        await using var command = Command(c, t, sql);
        foreach (var (name, value) in parameters) Add(command, name, value);
        await using var reader = await command.ExecuteReaderAsync(token);
        while (await reader.ReadAsync(token)) read(reader);
    }

    private DbCommand Command(DbConnection c, DbTransaction? t, string sql)
    {
        var command = c.CreateCommand();
        command.Transaction = t;
        command.CommandText = SqlIdentifierQuoter.Quote(sql, dialect, SqlIdentifiers);
        return command;
    }

    private async Task<int> ExecuteAsync(DbConnection c, DbTransaction? t, string sql, CancellationToken token, params (string, object)[] parameters)
    {
        await using var command = Command(c, t, sql);
        foreach (var (name, value) in parameters) Add(command, name, value);
        return await command.ExecuteNonQueryAsync(token);
    }

    private async Task<object?> ScalarAsync(DbConnection c, DbTransaction? t, string sql, CancellationToken token, params (string, object)[] parameters)
    {
        await using var command = Command(c, t, sql);
        foreach (var (name, value) in parameters) Add(command, name, value);
        return await command.ExecuteScalarAsync(token);
    }

    private static void Add(DbCommand command, string name, object value)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.Value = value;
        command.Parameters.Add(parameter);
    }

    private async Task<CharacterServiceResponse<T>> RetryDatabaseFailureAsync<T>(Func<Task<CharacterServiceResponse<T>>> action, CancellationToken token)
    {
        CharacterServiceResponse<T>? last = null;
        for (var attempt = 1; attempt <= 3; attempt++)
        {
            token.ThrowIfCancellationRequested();
            last = await action();
            if (last.Result != (int)CharacterServiceResult.DatabaseFailure || attempt == 3) return last;
            _metrics.TransactionRetried(RepositoryName);
            await Task.Delay(TimeSpan.FromMilliseconds(20 * (1 << (attempt - 1)) + Random.Shared.Next(0, 20)), token);
        }

        return last!;
    }

    private CharacterServiceResponse<T> FailFromDatabase<T>(Exception exception, string operation, string id = "")
    {
        var kind = dialect.Classify(exception);
        _metrics.DatabaseError(RepositoryName, kind);
        if (LogThrottle.Shared.TryPass($"db:CombatRepository:{operation}:{kind}", out var suppressed))
            _logger.LogError(exception, "[CombatRepository.{Operation}] Database exception. Kind: {Kind} RequestId: {RequestId} Suppressed: {Suppressed}", operation, kind, id, suppressed);
        return Fail<T>(kind == DatabaseErrorKind.DuplicateKey ? CharacterServiceResult.RequestConflict : CharacterServiceResult.DatabaseFailure, id);
    }

    private static CharacterServiceResponse<T> Ok<T>(T data, string requestId = "") => new() { Result = 0, Data = data, RequestId = requestId };
    private static CharacterServiceResponse<T> Fail<T>(CharacterServiceResult result, string id = "") => new() { Result = (int)result, RequestId = id };
    private static bool ValidRequestId(string id) => Guid.TryParseExact(id, "N", out _);
    private static bool ValidOwner(string id) => !string.IsNullOrWhiteSpace(id) && id.Length <= 96;
    private static string Hash<T>(T value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(value)))).ToLowerInvariant();
}
