using System.Data.Common;

using Microsoft.Extensions.Logging.Abstractions;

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
public sealed partial class QuestRepository(IRelationalConnectionFactory connections, IDatabaseDialect dialect, DbWorkerOptions options,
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
        "Kind", "Exp", "IsDelete", "Quantity", "CharacterRuntime", "OwnerId", "OwnerEpoch", "LeaseExpiresAtUnixMs",
        "ClassCode", "CharacterSkill", "SkillId", "SkillLevel", "LearnedAtUnixMs", "Type", "ImageNumber", "LevelExp", "NeedExp"
    ];

    public async Task<CharacterServiceResponse<QuestListData>> ListAsync(QuestListRequestData request, CancellationToken token)
    {
        if (request.CharacterId <= 0)
        {
            return Fail<QuestListData>(QuestResult.InvalidRequest);
        }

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
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            return FailFromDatabase<QuestListData>(exception, nameof(ListAsync));
        }
    }

    public Task<CharacterServiceResponse<QuestCommandResultData>> AcceptAsync(QuestCommandRequestData request, CancellationToken token)
        => RetryDatabaseFailureAsync(() => AcceptAttemptAsync(request, token), token);

    private async Task<CharacterServiceResponse<QuestCommandResultData>> AcceptAttemptAsync(QuestCommandRequestData request,
        CancellationToken token)
    {
        if (!ValidCommand(request))
        {
            return Fail<QuestCommandResultData>(QuestResult.InvalidRequest, request.CommandId);
        }

        try
        {
            var definition = (await DefinitionsAsync(token)).FirstOrDefault(quest => quest.QuestId == request.QuestId);
            if (definition is null)
            {
                return Fail<QuestCommandResultData>(QuestResult.NotFound, request.CommandId);
            }

            using var writeLease = await DatabaseWriteGate.EnterAsync(dialect.Provider, token);
            await using var connection = await connections.OpenAsync("Game", token);
            await using var transaction = await dialect.BeginWriteTransactionAsync(connection, token);

            var payloadHash = Hash(request);
            var existing = await ReceiptAsync<QuestCommandResultData>(
                connection, transaction, request.CommandId, "quest-accept", payloadHash, token);
            if (existing is not null)
            {
                return existing;
            }

            if (!await ReserveReceiptAsync(connection, transaction, request.CommandId, "quest-accept", payloadHash, token))
            {
                await transaction.RollbackAsync(token);
                return Fail<QuestCommandResultData>(QuestResult.Unavailable, request.CommandId);
            }

            var now = await dialect.GetDatabaseUnixMillisecondsAsync(connection, transaction, token);
            var level = await OwnedLevelAsync(connection, transaction, request, now, token);
            if (level is null)
            {
                await transaction.RollbackAsync(token);
                return Fail<QuestCommandResultData>(QuestResult.NotFound, request.CommandId);
            }

            if (Convert.ToInt32(level) < definition.RequiredLevel)
            {
                await transaction.RollbackAsync(token);
                return Fail<QuestCommandResultData>(QuestResult.LevelTooLow, request.CommandId);
            }

            var active = Convert.ToInt32(await ScalarAsync(connection, transaction,
                "SELECT COUNT(*) FROM CharacterQuest WHERE CharacterId=@id AND Status<2", token, ("@id", request.CharacterId)));
            if (active >= MaxActiveQuests)
            {
                await transaction.RollbackAsync(token);
                return Fail<QuestCommandResultData>(QuestResult.Unavailable, request.CommandId);
            }

            // 이미 수락했거나 보상까지 받은 퀘스트는 다시 수락하지 않는다. PRIMARY KEY 가 그것을 막는다.
            var rows = await ExecuteAsync(connection, transaction,
                "INSERT INTO CharacterQuest (CharacterId,QuestId,Progress,Status,AcceptedAtUnixMs)"
                + " SELECT @id,@quest,0,0,@now"
                + " WHERE NOT EXISTS (SELECT 1 FROM CharacterQuest WHERE CharacterId=@id AND QuestId=@quest)", token,
                ("@id", request.CharacterId), ("@quest", request.QuestId), ("@now", now));
            if (rows != 1)
            {
                await transaction.RollbackAsync(token);
                return Fail<QuestCommandResultData>(QuestResult.AlreadyAccepted, request.CommandId);
            }

            var response = Ok(
                new QuestCommandResultData { QuestId = request.QuestId, Status = (int)QuestStatus.Active }, request.CommandId);
            await CompleteReceiptAsync(connection, transaction, request.CommandId, response, token);
            await transaction.CommitAsync(token);
            return response;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            return FailFromDatabase<QuestCommandResultData>(exception, nameof(AcceptAsync), request.CommandId);
        }
    }

    /// <summary>writer lease를 쥔 소유자에게만 현재 레벨을 잠금 읽기로 돌려준다. 아니면 null이다.</summary>
    private Task<object?> OwnedLevelAsync(DbConnection connection, DbTransaction transaction, QuestCommandRequestData request, long now,
        CancellationToken token)
        => ScalarAsync(connection, transaction,
            "SELECT Character.Level FROM Character JOIN CharacterRuntime ON Character.CharacterId=CharacterRuntime.CharacterId"
            + " WHERE Character.CharacterId=@id AND Character.IsDelete=0 AND CharacterRuntime.OwnerId=@owner"
            + " AND CharacterRuntime.OwnerEpoch=@epoch AND CharacterRuntime.LeaseExpiresAtUnixMs>=@now"
            + (dialect.Provider == DatabaseProvider.Sqlite ? string.Empty : " FOR UPDATE"), token,
            ("@id", request.CharacterId), ("@owner", request.OwnerId), ("@epoch", request.OwnerEpoch), ("@now", now));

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
            "SELECT Quest.QuestId,Quest.Name,Quest.Kind,Quest.TargetId,Quest.TargetCount,Quest.RequiredLevel,"
            + "Quest.RewardExp,Quest.RewardGold,Quest.RewardItemCode,Item.Name,Item.Type,Item.ImageNumber"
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
}
