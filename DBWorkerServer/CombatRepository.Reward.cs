using System.Data.Common;
using SharedPersistence;
using SharedProtocol;

namespace DBWorkerServer;

// NPC 처치 보상: 경험치·레벨·골드·드롭 아이템·파티 경험치·퀘스트 진행도·스킬 습득을 한 트랜잭션으로 반영한다.
public sealed partial class CombatRepository
{
    public Task<CharacterServiceResponse<CombatRewardData>> RewardAsync(CombatRewardRequest request, CancellationToken token)
        => RetryDatabaseFailureAsync(() => RewardAttemptAsync(request, token), token);

    private async Task<CharacterServiceResponse<CombatRewardData>> RewardAttemptAsync(CombatRewardRequest request, CancellationToken token)
    {
        if (!ValidRewardRequest(request))
        {
            return Fail<CombatRewardData>(CharacterServiceResult.InvalidRequest, request.RequestId);
        }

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
            var existing = await ReceiptAsync<CombatRewardData>(
                connection, transaction, request.RequestId, "combat-reward", payloadHash, token);
            if (existing is not null)
            {
                return existing;
            }

            if (!await ReserveReceiptAsync(connection, transaction, request.RequestId, "combat-reward", payloadHash, token))
            {
                await transaction.RollbackAsync(token);
                return Fail<CombatRewardData>(CharacterServiceResult.DatabaseFailure, request.RequestId);
            }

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
            {
                await transaction.RollbackAsync(token);
                return Fail<CombatRewardData>(CharacterServiceResult.InvalidRequest, request.RequestId);
            }

            var startLevel = level;
            (level, exp) = LevelUp(levels, level, exp);
            await ExecuteAsync(connection, transaction,
                "UPDATE Character SET Exp=@exp,Level=@level,Gold=@gold WHERE CharacterId=@id", token,
                ("@exp", exp), ("@level", level), ("@gold", gold), ("@id", request.CharacterId));

            var partyRewards = await RewardPartyAsync(connection, transaction, request, share, levels, token);
            var (granted, inventoryFull) = await GrantDropItemsAsync(connection, transaction, request, stacks, token);

            // 퀘스트 진행도를 같은 트랜잭션에서 올린다. 이미 열려 있는 트랜잭션이라 왕복이 늘지 않는다.
            if (request.NpcTypeId > 0)
            {
                await quests.AdvanceKillProgressAsync(
                    connection, transaction, request.CharacterId, request.NpcTypeId, questDefinitions, token);
            }

            var learned = await LearnUnlockedSkillsAsync(
                connection, transaction, request.CharacterId, skills, startLevel, level, now, token);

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
            foreach (var member in partyRewards)
            {
                ranking?.Record(member.CharacterId, member.Level, killDelta: 0);
            }

            return response;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            return FailFromDatabase<CombatRewardData>(exception, nameof(RewardAsync), request.RequestId);
        }
    }

    private static bool ValidRewardRequest(CombatRewardRequest request)
        => ValidRequestId(request.RequestId) && request.CharacterId > 0 && ValidOwner(request.OwnerId) && request.OwnerEpoch > 0
            && request.Exp >= 0 && request.Gold >= 0 && request.ItemCodes.Count <= CombatRewardRequest.MaxItemCodes
            && request.PartyMemberIds.Count <= 8 && !request.PartyMemberIds.Contains(request.CharacterId)
            && request.PartyMemberIds.Distinct().Count() == request.PartyMemberIds.Count;

    /// <summary>경험치가 여러 레벨을 한 번에 넘길 수 있으므로 더 이상 넘지 못할 때까지 반복한다.</summary>
    private static (int Level, long Exp) LevelUp(Dictionary<int, long> levels, int level, long exp)
    {
        while (levels.TryGetValue(level, out var need) && need > 0 && exp >= need)
        {
            exp -= need;
            level++;
        }

        return (level, exp);
    }

    /// <summary>파티원 몫도 같은 트랜잭션 안에서 반영한다. 따로 커밋하면 중간 실패가 곧 경험치 유실이다.</summary>
    private async Task<List<PartyRewardData>> RewardPartyAsync(DbConnection connection, DbTransaction transaction,
        CombatRewardRequest request, long share, Dictionary<int, long> levels, CancellationToken token)
    {
        var partyRewards = new List<PartyRewardData>();
        foreach (var memberId in request.PartyMemberIds)
        {
            if (share <= 0)
            {
                break;
            }

            var member = await MemberProgressAsync(connection, transaction, memberId, token);
            if (member is null)
            {
                continue;
            }

            var (memberLevel, memberExp) = member.Value;
            var memberStartLevel = memberLevel;
            memberExp += share;
            (memberLevel, memberExp) = LevelUp(levels, memberLevel, memberExp);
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

        return partyRewards;
    }

    /// <summary>드롭 아이템을 넣는다. 쌓을 수 있으면 기존 칸에 쌓고, 인벤토리가 가득 차면 그 아이템은 버린다.</summary>
    private async Task<(List<int> Granted, bool InventoryFull)> GrantDropItemsAsync(DbConnection connection, DbTransaction transaction,
        CombatRewardRequest request, Dictionary<int, int> stacks, CancellationToken token)
    {
        var granted = new List<int>();
        var inventoryFull = false;
        var owned = await InventoryCountAsync(connection, transaction, request.CharacterId, token);
        foreach (var code in request.ItemCodes)
        {
            if (!stacks.TryGetValue(code, out var maxStack))
            {
                continue;
            }

            if (await TryStackAsync(connection, transaction, request.CharacterId, code, maxStack, token))
            {
                granted.Add(code);
                continue;
            }

            if (owned >= options.InventoryCapacity)
            {
                inventoryFull = true;
                continue;
            }

            await ExecuteAsync(connection, transaction, "INSERT INTO CharacterItem (CharacterId,Code,Quantity) VALUES (@id,@code,1)", token,
                ("@id", request.CharacterId), ("@code", code));
            owned++;
            granted.Add(code);
        }

        return (granted, inventoryFull);
    }

    /// <summary>레벨업으로 새로 조건을 만족한 스킬은 그 자리에서 습득한다. 이미 배운 스킬은 PRIMARY KEY가 막는다.</summary>
    private async Task<List<int>> LearnUnlockedSkillsAsync(DbConnection connection, DbTransaction transaction, long characterId,
        List<(int SkillId, int RequiredLevel)> skills, int startLevel, int level, long now, CancellationToken token)
    {
        var learned = new List<int>();
        foreach (var skill in skills.Where(skill => skill.RequiredLevel > startLevel && skill.RequiredLevel <= level))
        {
            await ExecuteAsync(connection, transaction,
                "INSERT INTO CharacterSkill (CharacterId,SkillId,SkillLevel,LearnedAtUnixMs) SELECT @id,@skill,1,@now"
                + " WHERE NOT EXISTS (SELECT 1 FROM CharacterSkill WHERE CharacterId=@id AND SkillId=@skill)", token,
                ("@id", characterId), ("@skill", skill.SkillId), ("@now", now));
            learned.Add(skill.SkillId);
        }

        return learned;
    }

    /// <summary>파티원의 현재 레벨·경험치. 지워진 캐릭터면 null이다. lease는 보지 않는다 — 이 캐릭터의 주인은 다른 Field일 수 있다.</summary>
    private async Task<(int Level, long Exp)?> MemberProgressAsync(DbConnection connection, DbTransaction transaction, long characterId,
        CancellationToken token)
    {
        await using var command = Command(connection, transaction, "SELECT Level,Exp FROM Character WHERE CharacterId=@id AND IsDelete=0"
            + (dialect.Provider == DatabaseProvider.Sqlite ? string.Empty : " FOR UPDATE"));
        Add(command, "@id", characterId);

        await using var reader = await command.ExecuteReaderAsync(token);
        if (!await reader.ReadAsync(token))
        {
            return null;
        }

        return (Convert.ToInt32(reader.GetValue(0)), Convert.ToInt64(reader.GetValue(1)));
    }

    /// <summary>
    /// 커밋된 보상을 BI 로그로 남긴다. 여기서 남기는 것은 DBWorker만 확실히 아는 사실 —
    /// 실제로 오른 레벨, 실제로 들어간 아이템, 변동 뒤 잔액 — 뿐이다.
    /// NPC 종류·스킬처럼 Field만 아는 것은 Field가 따로 보낸다.
    /// </summary>
    private void LogReward(CombatRewardRequest request, CombatRewardData data, int startLevel, long now)
    {
        if (gameLog is null)
        {
            return;
        }

        var records = new List<GameEventRecord>();
        for (var level = startLevel + 1; level <= data.Level; level++)
        {
            records.Add(Event(GameEventType.LevelUp, now, request.CharacterId, level));
        }

        foreach (var member in data.PartyRewards.Where(member => member.LeveledUp))
        {
            records.Add(Event(GameEventType.LevelUp, now, member.CharacterId, member.Level, 0, 0, "party"));
        }

        foreach (var code in data.GrantedItemCodes)
        {
            records.Add(Event(GameEventType.ItemGain, now, request.CharacterId, code, 1, 0, "npc_drop"));
        }

        if (request.Gold > 0)
        {
            records.Add(Event(GameEventType.CurrencyChange, now, request.CharacterId, request.Gold, data.Gold, 0, "npc_kill"));
        }

        if (records.Count > 0)
        {
            gameLog.Enqueue(records);
        }
    }

    private GameEventRecord Event(string type, long now, long characterId, long a, long b = 0, long c = 0, string detail = "")
        => new()
        {
            EventType = type,
            OccurredAtUnixMs = now,
            WorldId = options.WorldId,
            CharacterId = characterId,
            IntA = a,
            IntB = b,
            IntC = c,
            Detail = detail,
        };

    /// <summary>lease를 쥔 소유자에게만 현재 레벨·경험치·골드를 돌려준다. 아니면 null이다.</summary>
    private async Task<(int Level, long Exp, long Gold)?> ProgressAsync(DbConnection connection, DbTransaction transaction,
        CombatRewardRequest request, long now, CancellationToken token)
    {
        await using var command = Command(connection, transaction,
            "SELECT Character.Level,Character.Exp,Character.Gold"
            + " FROM Character JOIN CharacterRuntime ON Character.CharacterId=CharacterRuntime.CharacterId"
            + " WHERE Character.CharacterId=@id AND Character.IsDelete=0 AND CharacterRuntime.OwnerId=@owner"
            + " AND CharacterRuntime.OwnerEpoch=@epoch AND CharacterRuntime.LeaseExpiresAtUnixMs>=@now"
            // 잠금 읽기다. 읽은 경험치·골드에 더해 절대값으로 쓰므로, 격리 수준에 기대지 않고 읽은 뒤 쓰기 전까지 아무도 바꾸지 못하게 한다.
            + (dialect.Provider == DatabaseProvider.Sqlite ? string.Empty : " FOR UPDATE"));
        Add(command, "@id", request.CharacterId);
        Add(command, "@owner", request.OwnerId);
        Add(command, "@epoch", request.OwnerEpoch);
        Add(command, "@now", now);

        await using var reader = await command.ExecuteReaderAsync(token);
        if (!await reader.ReadAsync(token))
        {
            return null;
        }

        return (Convert.ToInt32(reader.GetValue(0)), Convert.ToInt64(reader.GetValue(1)), Convert.ToInt64(reader.GetValue(2)));
    }

    /// <summary>
    /// 스택 가능한 아이템이면 여유 있는 칸을 하나 채운다. 채웠으면 true다.
    /// 하위 질의를 파생 테이블로 한 번 감싸는 이유는 MySQL이 갱신 중인 표를 그대로 다시 읽는 것을 막기 때문이다(ERROR 1093).
    /// </summary>
    private async Task<bool> TryStackAsync(DbConnection connection, DbTransaction transaction, long characterId, int code, int maxStack,
        CancellationToken token)
        => maxStack > 1 && await ExecuteAsync(connection, transaction,
            "UPDATE CharacterItem SET Quantity=Quantity+1 WHERE CharacterItemId=(SELECT picked FROM (SELECT CharacterItemId AS picked"
            + " FROM CharacterItem WHERE CharacterId=@id AND Code=@code AND Status=0 AND Quantity<@max ORDER BY CharacterItemId LIMIT 1)"
            + " AS pick)",
            token, ("@id", characterId), ("@code", code), ("@max", maxStack)) == 1;

    private async Task<int> InventoryCountAsync(DbConnection connection, DbTransaction transaction, long characterId,
        CancellationToken token)
        => Convert.ToInt32(await ScalarAsync(connection, transaction,
            "SELECT COUNT(*) FROM CharacterItem WHERE CharacterId=@id AND Status=0", token, ("@id", characterId)));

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
        await ReadAsync(connection, null,
            "SELECT SkillId,RequiredLevel FROM Skill WHERE Enabled=1 AND (ClassCode=@class OR ClassCode=255) ORDER BY SkillId", token,
            reader => skills.Add((Convert.ToInt32(reader.GetValue(0)), Convert.ToInt32(reader.GetValue(1)))), ("@class", (int)classCode));
        return skills;
    }
}
