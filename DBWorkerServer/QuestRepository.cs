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
/// 퀘스트.
///
/// <b>진행도를 어디에 둘 것인가</b>가 이 기능의 설계 문제다. 처치할 때마다 DB에 쓰면 왕복이 늘고,
/// 메모리에 두고 주기 저장하면 서버가 죽을 때 그만큼 사라진다.
///
/// 여기서는 세 번째 답을 골랐다 — <b>이미 열려 있는 트랜잭션에 얹는다.</b>
/// NPC를 처치하면 어차피 보상 트랜잭션(<see cref="CombatRepository"/>)이 한 번 돈다.
/// 그 안에서 진행도를 함께 갱신하면 왕복이 늘지 않고, 보상과 진행도가 따로 커밋되어 어긋나지도 않으며,
/// 프로세스가 죽어도 "보상은 받았는데 진행도는 없다"가 생기지 않는다.
/// 진행도 갱신이 처치보다 잦은 종류(채집·이동 등)가 생기면 그때는 다시 판단해야 한다.
/// </summary>
public sealed class QuestRepository(IRelationalConnectionFactory connections, IDatabaseDialect dialect, DbWorkerOptions options,
    ILogger<QuestRepository>? logger = null, DbWorkerMetrics? metrics = null, GameLogWriter? gameLog = null)
{
    private const string RepositoryName = "quest";

    /// <summary>한 캐릭터가 동시에 진행할 수 있는 퀘스트 수.</summary>
    private const int MaxActiveQuests = 10;

    private readonly ILogger _logger = logger ?? NullLogger<QuestRepository>.Instance;
    private readonly DbWorkerMetrics _metrics = metrics ?? new DbWorkerMetrics();

    private static readonly string[] SqlIdentifiers =
    [
        "AcceptedAtUnixMs", "CompletedAtUnixMs", "CharacterQuest", "OperationReceipt", "RewardItemCode",
        "RequiredLevel", "CharacterItem", "CharacterId", "TargetCount", "ResponseJson", "PayloadHash",
        "RewardGold", "RewardExp", "RequestId", "Operation", "Character", "TargetId", "MaxStack",
        "Progress", "Enabled", "QuestId", "Status", "Quest", "Level", "Gold", "Item", "Code", "Name",
        "Kind", "Exp", "IsDelete", "Quantity", "CharacterRuntime", "OwnerId", "OwnerEpoch", "LeaseExpiresAtUnixMs", "ClassCode", "CharacterSkill", "SkillId", "SkillLevel", "LearnedAtUnixMs", "Type", "ImageNumber", "LevelExp", "NeedExp"
    ];

    public async Task<CharacterServiceResponse<QuestListData>> ListAsync(QuestListRequestData request, CancellationToken token)
    {
        if (request.CharacterId <= 0) return Fail<QuestListData>(QuestResult.InvalidRequest);
        try
        {
            var data = new QuestListData { Quests = await DefinitionsAsync(token) };
            await using var connection = await connections.OpenAsync("Game", token);
            await ReadAsync(connection, null, "SELECT QuestId,Progress,Status FROM CharacterQuest WHERE CharacterId=@id", token,
                reader => data.Progress.Add(new QuestProgressData
                {
                    QuestId = Convert.ToInt32(reader.GetValue(0)),
                    Progress = Convert.ToInt32(reader.GetValue(1)),
                    Status = Convert.ToInt32(reader.GetValue(2)),
                }), ("@id", request.CharacterId));
            return Ok(data);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception exception) { return FailFromDatabase<QuestListData>(exception, nameof(ListAsync)); }
    }

    public Task<CharacterServiceResponse<QuestCommandResultData>> AcceptAsync(QuestCommandRequestData request, CancellationToken token)
        => RetryDatabaseFailureAsync(() => AcceptAttemptAsync(request, token), token);

    private async Task<CharacterServiceResponse<QuestCommandResultData>> AcceptAttemptAsync(QuestCommandRequestData request, CancellationToken token)
    {
        if (!ValidId(request.CommandId) || request.CharacterId <= 0 || request.QuestId <= 0 || !ValidOwner(request.OwnerId) || request.OwnerEpoch <= 0)
            return Fail<QuestCommandResultData>(QuestResult.InvalidRequest, request.CommandId);
        try
        {
            var definition = (await DefinitionsAsync(token)).FirstOrDefault(quest => quest.QuestId == request.QuestId);
            if (definition is null) return Fail<QuestCommandResultData>(QuestResult.NotFound, request.CommandId);

            using var writeLease = await DatabaseWriteGate.EnterAsync(dialect.Provider, token);
            await using var connection = await connections.OpenAsync("Game", token);
            await using var transaction = await dialect.BeginWriteTransactionAsync(connection, token);

            var payloadHash = Hash(request);
            var existing = await ReceiptAsync<QuestCommandResultData>(connection, transaction, request.CommandId, "quest-accept", payloadHash, token);
            if (existing is not null) return existing;
            if (!await ReserveReceiptAsync(connection, transaction, request.CommandId, "quest-accept", payloadHash, token))
            { await transaction.RollbackAsync(token); return Fail<QuestCommandResultData>(QuestResult.Unavailable, request.CommandId); }
            var now = await dialect.GetDatabaseUnixMillisecondsAsync(connection, transaction, token);
            var level = await ScalarAsync(connection, transaction,
                "SELECT Character.Level FROM Character JOIN CharacterRuntime ON Character.CharacterId=CharacterRuntime.CharacterId"
                + " WHERE Character.CharacterId=@id AND Character.IsDelete=0 AND CharacterRuntime.OwnerId=@owner"
                + " AND CharacterRuntime.OwnerEpoch=@epoch AND CharacterRuntime.LeaseExpiresAtUnixMs>=@now"
                + (dialect.Provider == DatabaseProvider.Sqlite ? string.Empty : " FOR UPDATE"), token,
                ("@id", request.CharacterId), ("@owner", request.OwnerId), ("@epoch", request.OwnerEpoch), ("@now", now));
            if (level is null) { await transaction.RollbackAsync(token); return Fail<QuestCommandResultData>(QuestResult.NotFound, request.CommandId); }
            if (Convert.ToInt32(level) < definition.RequiredLevel)
            { await transaction.RollbackAsync(token); return Fail<QuestCommandResultData>(QuestResult.LevelTooLow, request.CommandId); }

            var active = Convert.ToInt32(await ScalarAsync(connection, transaction,
                "SELECT COUNT(*) FROM CharacterQuest WHERE CharacterId=@id AND Status<2", token, ("@id", request.CharacterId)));
            if (active >= MaxActiveQuests) { await transaction.RollbackAsync(token); return Fail<QuestCommandResultData>(QuestResult.Unavailable, request.CommandId); }

            // 이미 수락했거나 보상까지 받은 퀘스트는 다시 수락하지 않는다. PRIMARY KEY 가 그것을 막는다.
            var rows = await ExecuteAsync(connection, transaction,
                "INSERT INTO CharacterQuest (CharacterId,QuestId,Progress,Status,AcceptedAtUnixMs)"
                + " SELECT @id,@quest,0,0,@now WHERE NOT EXISTS (SELECT 1 FROM CharacterQuest WHERE CharacterId=@id AND QuestId=@quest)", token,
                ("@id", request.CharacterId), ("@quest", request.QuestId), ("@now", now));
            if (rows != 1) { await transaction.RollbackAsync(token); return Fail<QuestCommandResultData>(QuestResult.AlreadyAccepted, request.CommandId); }

            var response = Ok(new QuestCommandResultData { QuestId = request.QuestId, Status = (int)QuestStatus.Active }, request.CommandId);
            await CompleteReceiptAsync(connection, transaction, request.CommandId, response, token);
            await transaction.CommitAsync(token);
            return response;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception exception) { return FailFromDatabase<QuestCommandResultData>(exception, nameof(AcceptAsync), request.CommandId); }
    }

    public Task<CharacterServiceResponse<QuestCommandResultData>> CompleteAsync(QuestCommandRequestData request, CancellationToken token)
        => RetryDatabaseFailureAsync(() => CompleteAttemptAsync(request, token), token);

    private async Task<CharacterServiceResponse<QuestCommandResultData>> CompleteAttemptAsync(QuestCommandRequestData request, CancellationToken token)
    {
        if (!ValidId(request.CommandId) || request.CharacterId <= 0 || request.QuestId <= 0 || !ValidOwner(request.OwnerId) || request.OwnerEpoch <= 0)
            return Fail<QuestCommandResultData>(QuestResult.InvalidRequest, request.CommandId);
        try
        {
            var definition = (await DefinitionsAsync(token)).FirstOrDefault(quest => quest.QuestId == request.QuestId);
            if (definition is null) return Fail<QuestCommandResultData>(QuestResult.NotFound, request.CommandId);
            var levels = await LevelCurveAsync(token);
            var skills = await new SkillRepository(connections, dialect).ListAsync(token);
            if (skills.Result != 0 || skills.Data is null) return Fail<QuestCommandResultData>(QuestResult.Unavailable, request.CommandId);
            var maxStack = definition.RewardItemCode > 0 ? await MaxStackAsync(definition.RewardItemCode, token) : 1;

            using var writeLease = await DatabaseWriteGate.EnterAsync(dialect.Provider, token);
            await using var connection = await connections.OpenAsync("Game", token);
            await using var transaction = await dialect.BeginWriteTransactionAsync(connection, token);
            var payloadHash = Hash(request);
            var existing = await ReceiptAsync<QuestCommandResultData>(connection, transaction, request.CommandId, "quest-complete", payloadHash, token);
            if (existing is not null) return existing;
            if (!await ReserveReceiptAsync(connection, transaction, request.CommandId, "quest-complete", payloadHash, token))
            { await transaction.RollbackAsync(token); return Fail<QuestCommandResultData>(QuestResult.Unavailable, request.CommandId); }

            // 완료 표시를 조건부로 건다. 두 요청이 동시에 들어와도 여기서 하나만 통과한다.
            var now = await dialect.GetDatabaseUnixMillisecondsAsync(connection, transaction, token);


            int level;
            int classCode;
            long exp;
            long gold;
            await using (var command = Command(connection, transaction,
                "SELECT Character.Level,Character.Exp,Character.Gold,Character.ClassCode FROM Character JOIN CharacterRuntime ON Character.CharacterId=CharacterRuntime.CharacterId"
                + " WHERE Character.CharacterId=@id AND Character.IsDelete=0 AND CharacterRuntime.OwnerId=@owner AND CharacterRuntime.OwnerEpoch=@epoch"
                + " AND CharacterRuntime.LeaseExpiresAtUnixMs>=@now"
                + (dialect.Provider == DatabaseProvider.Sqlite ? string.Empty : " FOR UPDATE")))
            {
                Add(command, "@id", request.CharacterId); Add(command, "@owner", request.OwnerId); Add(command, "@epoch", request.OwnerEpoch); Add(command, "@now", now);
                await using var reader = await command.ExecuteReaderAsync(token);
                if (!await reader.ReadAsync(token))
                { await transaction.RollbackAsync(token); return Fail<QuestCommandResultData>(QuestResult.Unavailable, request.CommandId); }
                level = Convert.ToInt32(reader.GetValue(0));
                exp = Convert.ToInt64(reader.GetValue(1));
                gold = Convert.ToInt64(reader.GetValue(2));
                classCode = Convert.ToInt32(reader.GetValue(3));
            }

            var completed = await ExecuteAsync(connection, transaction,
                "UPDATE CharacterQuest SET Status=2,CompletedAtUnixMs=@now WHERE CharacterId=@id AND QuestId=@quest AND Status=1", token,
                ("@now", now), ("@id", request.CharacterId), ("@quest", request.QuestId));
            if (completed != 1) { await transaction.RollbackAsync(token); return Fail<QuestCommandResultData>(QuestResult.NotCompletable, request.CommandId); }

            if (definition.RewardItemCode > 0)
            {
                var owned = Convert.ToInt32(await ScalarAsync(connection, transaction,
                    "SELECT COUNT(*) FROM CharacterItem WHERE CharacterId=@id AND Status=0", token, ("@id", request.CharacterId)));
                if (owned + 1 > options.InventoryCapacity)
                { await transaction.RollbackAsync(token); return Fail<QuestCommandResultData>(QuestResult.InventoryFull, request.CommandId); }
                await ExecuteAsync(connection, transaction, "INSERT INTO CharacterItem (CharacterId,Code,Quantity) VALUES (@id,@code,@quantity)", token,
                    ("@id", request.CharacterId), ("@code", definition.RewardItemCode), ("@quantity", Math.Min(1, maxStack)));
            }

            exp += definition.RewardExp;
            if (!GoldMath.TryAdd(gold, definition.RewardGold, out gold))
            { await transaction.RollbackAsync(token); return Fail<QuestCommandResultData>(QuestResult.InvalidRequest, request.CommandId); }
            while (levels.TryGetValue(level, out var need) && need > 0 && exp >= need) { exp -= need; level++; }
            await ExecuteAsync(connection, transaction, "UPDATE Character SET Exp=@exp,Level=@level,Gold=@gold WHERE CharacterId=@id", token,
                ("@exp", exp), ("@level", level), ("@gold", gold), ("@id", request.CharacterId));

            var learned = new List<int>();
            foreach (var skill in skills.Data.Skills.Where(skill => skill.RequiredLevel <= level && (skill.ClassCode == classCode || skill.ClassCode == 255)))
            {
                var inserted = await ExecuteAsync(connection, transaction,
                    "INSERT INTO CharacterSkill (CharacterId,SkillId,SkillLevel,LearnedAtUnixMs)"
                    + " SELECT @id,@skill,1,@now WHERE NOT EXISTS (SELECT 1 FROM CharacterSkill WHERE CharacterId=@id AND SkillId=@skill)", token,
                    ("@id", request.CharacterId), ("@skill", skill.SkillId), ("@now", now));
                if (inserted == 1) learned.Add(skill.SkillId);
            }

            var response = Ok(new QuestCommandResultData
            {
                QuestId = request.QuestId,
                Status = (int)QuestStatus.Rewarded,
                Progress = definition.TargetCount,
                Level = level,
                Exp = exp,
                Gold = gold,
                RewardItemCode = definition.RewardItemCode,
                LearnedSkillIds = learned,
            }, request.CommandId);
            await CompleteReceiptAsync(connection, transaction, request.CommandId, response, token);
            await transaction.CommitAsync(token);

            gameLog?.Enqueue(new GameEventRecord
            {
                EventType = GameEventType.CurrencyChange, OccurredAtUnixMs = now, WorldId = options.WorldId,
                CharacterId = request.CharacterId, IntA = definition.RewardGold, IntB = gold, Detail = "quest",
            });
            return response;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception exception) { return FailFromDatabase<QuestCommandResultData>(exception, nameof(CompleteAsync), request.CommandId); }
    }

    /// <summary>
    /// NPC 종류 하나를 처치했을 때 오르는 진행도. <b>보상 트랜잭션 안에서</b> 불린다.
    /// 목표를 채우면 그 자리에서 "완료 가능"으로 바꾼다 — 따로 훑는 배치가 필요 없다.
    /// </summary>
    public async Task AdvanceKillProgressAsync(DbConnection connection, DbTransaction transaction, long characterId, int npcTypeId,
        IReadOnlyList<QuestData> definitions, CancellationToken token)
    {
        foreach (var quest in definitions.Where(quest => quest.Kind == 0 && quest.TargetId == npcTypeId))
        {
            await ExecuteAsync(connection, transaction,
                "UPDATE CharacterQuest SET Progress=Progress+1 WHERE CharacterId=@id AND QuestId=@quest AND Status=0", token,
                ("@id", characterId), ("@quest", quest.QuestId));
            await ExecuteAsync(connection, transaction,
                "UPDATE CharacterQuest SET Status=1 WHERE CharacterId=@id AND QuestId=@quest AND Status=0 AND Progress>=@target", token,
                ("@id", characterId), ("@quest", quest.QuestId), ("@target", quest.TargetCount));
        }
    }

    /// <summary>퀘스트 정의. Master DB의 정적 자료라 Game 트랜잭션 밖에서 읽는다.</summary>
    public async Task<List<QuestData>> DefinitionsAsync(CancellationToken token)
    {
        await using var connection = await connections.OpenReadAsync("Master", token);
        var quests = new List<QuestData>();
        await ReadAsync(connection, null,
            "SELECT Quest.QuestId,Quest.Name,Quest.Kind,Quest.TargetId,Quest.TargetCount,Quest.RequiredLevel,Quest.RewardExp,Quest.RewardGold,Quest.RewardItemCode,Item.Name,Item.Type,Item.ImageNumber"
            + " FROM Quest LEFT JOIN Item ON Quest.RewardItemCode=Item.Code WHERE Quest.Enabled=1 ORDER BY Quest.QuestId", token,
            reader => quests.Add(new QuestData
            {
                QuestId = Convert.ToInt32(reader.GetValue(0)),
                Name = reader.GetString(1),
                Kind = Convert.ToInt32(reader.GetValue(2)),
                TargetId = Convert.ToInt32(reader.GetValue(3)),
                TargetCount = Convert.ToInt32(reader.GetValue(4)),
                RequiredLevel = Convert.ToInt32(reader.GetValue(5)),
                RewardExp = Convert.ToInt32(reader.GetValue(6)),
                RewardGold = Convert.ToInt32(reader.GetValue(7)),
                RewardItemCode = Convert.ToInt32(reader.GetValue(8)),
                RewardItemName = reader.IsDBNull(9) ? string.Empty : reader.GetString(9),
                RewardItemType = reader.IsDBNull(10) ? string.Empty : reader.GetString(10),
                RewardItemImage = reader.IsDBNull(11) ? 0 : Convert.ToInt32(reader.GetValue(11)),
            }));
        return quests;
    }

    private async Task<Dictionary<int, long>> LevelCurveAsync(CancellationToken token)
    {
        await using var connection = await connections.OpenReadAsync("Master", token);
        var levels = new Dictionary<int, long>();
        await ReadAsync(connection, null, "SELECT Level,NeedExp FROM LevelExp", token,
            reader => levels[Convert.ToInt32(reader.GetValue(0))] = Convert.ToInt64(reader.GetValue(1)));
        return levels;
    }

    private async Task<int> MaxStackAsync(int itemCode, CancellationToken token)
    {
        await using var connection = await connections.OpenReadAsync("Master", token);
        var value = await ScalarAsync(connection, null, "SELECT MaxStack FROM Item WHERE Code=@code", token, ("@code", itemCode));
        return value is null ? 1 : Math.Max(1, Convert.ToInt32(value));
    }

    // ---- 공통 실행기 ------------------------------------------------------------------------

    private async Task<CharacterServiceResponse<T>?> ReceiptAsync<T>(DbConnection c, DbTransaction t, string id, string operation, string hash, CancellationToken token)
    {
        await using var command = Command(c, t, "SELECT Operation,PayloadHash,ResponseJson FROM OperationReceipt WHERE RequestId=@id");
        Add(command, "@id", id);
        await using var reader = await command.ExecuteReaderAsync(token);
        if (!await reader.ReadAsync(token)) return null;
        if (reader.GetString(0) != operation || reader.GetString(1) != hash) return Fail<T>(QuestResult.RequestConflict, id);
        return JsonSerializer.Deserialize<CharacterServiceResponse<T>>(reader.GetString(2));
    }

    private async Task<bool> ReserveReceiptAsync(DbConnection c, DbTransaction t, string id, string operation, string hash, CancellationToken token)
    {
        try
        {
            await ExecuteAsync(c, t, "INSERT INTO OperationReceipt (RequestId,Operation,PayloadHash,ResponseJson,CompletedAtUnixMs) VALUES (@id,@operation,@hash,@empty,0)", token,
                ("@id", id), ("@operation", operation), ("@hash", hash), ("@empty", string.Empty));
            return true;
        }
        catch (Exception exception) when (dialect.Classify(exception) == DatabaseErrorKind.DuplicateKey)
        {
            _logger.LogWarning(exception, "[QuestRepository.ReserveReceipt] Same CommandId is already in progress.");
            return false;
        }
    }

    private Task CompleteReceiptAsync<T>(DbConnection c, DbTransaction t, string id, CharacterServiceResponse<T> response, CancellationToken token)
        => ExecuteAsync(c, t, "UPDATE OperationReceipt SET ResponseJson=@json,CompletedAtUnixMs=@time WHERE RequestId=@id", token,
            ("@id", id), ("@json", JsonSerializer.Serialize(response)), ("@time", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()));

    private DbCommand Command(DbConnection c, DbTransaction? t, string sql)
    {
        var command = c.CreateCommand();
        command.Transaction = t;
        command.CommandText = SqlIdentifierQuoter.Quote(sql, dialect, SqlIdentifiers);
        return command;
    }

    private async Task ReadAsync(DbConnection c, DbTransaction? t, string sql, CancellationToken token, Action<DbDataReader> read, params (string, object)[] parameters)
    {
        await using var command = Command(c, t, sql);
        foreach (var (name, value) in parameters) Add(command, name, value);
        await using var reader = await command.ExecuteReaderAsync(token);
        while (await reader.ReadAsync(token)) read(reader);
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
            if (last.Result != (int)QuestResult.Unavailable || attempt == 3) return last;
            _metrics.TransactionRetried(RepositoryName);
            await Task.Delay(TimeSpan.FromMilliseconds(20 * (1 << (attempt - 1)) + Random.Shared.Next(0, 20)), token);
        }

        return last!;
    }

    private CharacterServiceResponse<T> FailFromDatabase<T>(Exception exception, string operation, string id = "")
    {
        var kind = dialect.Classify(exception);
        _metrics.DatabaseError(RepositoryName, kind);
        if (LogThrottle.Shared.TryPass($"db:QuestRepository:{operation}:{kind}", out var suppressed))
            _logger.LogError(exception, "[QuestRepository.{Operation}] Database exception. Kind: {Kind} CommandId: {CommandId} Suppressed: {Suppressed}", operation, kind, id, suppressed);
        return Fail<T>(QuestResult.Unavailable, id);
    }

    private static CharacterServiceResponse<T> Ok<T>(T data, string commandId = "") => new() { Result = 0, Data = data, RequestId = commandId };
    private static CharacterServiceResponse<T> Fail<T>(QuestResult result, string id = "") => new() { Result = (int)result, RequestId = id };
    private static bool ValidId(string id) => Guid.TryParseExact(id, "N", out _);
    private static bool ValidOwner(string id) => !string.IsNullOrWhiteSpace(id) && id.Length <= 96;
    private static string Hash<T>(T value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(value)))).ToLowerInvariant();
}
