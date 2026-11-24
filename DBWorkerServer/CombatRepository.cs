using System.Data.Common;
using Microsoft.Extensions.Logging.Abstractions;
using SharedPersistence;
using SharedProtocol;

namespace DBWorkerServer;

/// <summary>
/// 전투·성장 수치의 원본(Master DB의 ClassStat·LevelExp·NpcType·NpcDrop)을 읽고,
/// NPC 처치 보상을 한 트랜잭션으로 반영한다.
/// 보상이 한 트랜잭션인 이유는 경험치·레벨·골드·아이템이 따로 커밋되면 중간 실패가 곧 아이템 복사·경험치 유실이기 때문이다.
/// </summary>
public sealed partial class CombatRepository(IRelationalConnectionFactory connections, IDatabaseDialect dialect, DbWorkerOptions options,
    QuestRepository quests, RankingService? ranking = null, ILogger<CombatRepository>? logger = null, DbWorkerMetrics? metrics = null,
    GameLogWriter? gameLog = null)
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
                "SELECT ClassCode,Level,MaxHp,Attack,Defence,MoveSpeed,AttackRange,AttackCooldownMs"
                + " FROM ClassStat ORDER BY ClassCode,Level", token,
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
                reader => data.LevelExps.Add(new LevelExpData
                {
                    Level = Convert.ToInt32(reader.GetValue(0)),
                    NeedExp = Convert.ToInt64(reader.GetValue(1)),
                }));

            await ReadAsync(connection, null,
                "SELECT NpcTypeId,Name,MaxHp,Attack,Defence,ExpReward,GoldReward,RespawnMs,AttackCooldownMs"
                + " FROM NpcType ORDER BY NpcTypeId", token,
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
                reader => data.Drops.Add(new DropEntryData
                {
                    NpcTypeId = Convert.ToInt32(reader.GetValue(0)),
                    ItemCode = Convert.ToInt32(reader.GetValue(1)),
                    Permille = Convert.ToInt32(reader.GetValue(2)),
                }));

            return Ok(data);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            return FailFromDatabase<CombatCatalogData>(exception, nameof(CatalogAsync));
        }
    }

    public Task<CharacterServiceResponse<object>> DiscardAsync(ItemDiscardRequest request, CancellationToken token)
        => RetryDatabaseFailureAsync(() => DiscardAttemptAsync(request, token), token);

    private async Task<CharacterServiceResponse<object>> DiscardAttemptAsync(ItemDiscardRequest request, CancellationToken token)
    {
        if (!ValidRequestId(request.CommandId) || request.CharacterId <= 0 || !ValidOwner(request.OwnerId)
            || request.OwnerEpoch <= 0 || request.CharacterItemId <= 0)
        {
            return Fail<object>(CharacterServiceResult.InvalidRequest, request.CommandId);
        }

        try
        {
            using var writeLease = await DatabaseWriteGate.EnterAsync(dialect.Provider, token);
            await using var connection = await connections.OpenAsync("Game", token);
            await using var transaction = await dialect.BeginWriteTransactionAsync(connection, token);

            var payloadHash = Hash(request);
            var existing = await ReceiptAsync<object>(connection, transaction, request.CommandId, "item-discard", payloadHash, token);
            if (existing is not null)
            {
                return existing;
            }

            if (!await ReserveReceiptAsync(connection, transaction, request.CommandId, "item-discard", payloadHash, token))
            {
                await transaction.RollbackAsync(token);
                return Fail<object>(CharacterServiceResult.DatabaseFailure, request.CommandId);
            }

            var now = await dialect.GetDatabaseUnixMillisecondsAsync(connection, transaction, token);
            if (!await HoldsLeaseAsync(connection, transaction, request, now, token))
            {
                await transaction.RollbackAsync(token);
                return Fail<object>(CharacterServiceResult.OwnershipMismatch, request.CommandId);
            }

            // 장착 중인 아이템은 버릴 수 없다. 먼저 벗어야 한다.
            if (await IsEquippedAsync(connection, transaction, request.CharacterId, request.CharacterItemId, token))
            {
                await transaction.RollbackAsync(token);
                return Fail<object>(CharacterServiceResult.InvalidRequest, request.CommandId);
            }

            var item = await ReadOwnedItemOrRollbackAsync(connection, transaction, request, token);
            if (item is null)
            {
                return Fail<object>(CharacterServiceResult.NotFound, request.CommandId);
            }

            // Status=2가 "버렸음"이다. 삭제하지 않는 이유는 장비 이력·수치 추적을 남기기 위해서다.
            var rows = await ExecuteAsync(connection, transaction,
                "UPDATE CharacterItem SET Status=2 WHERE CharacterItemId=@item AND CharacterId=@id AND Status=0", token,
                ("@item", request.CharacterItemId), ("@id", request.CharacterId));
            if (rows != 1)
            {
                await transaction.RollbackAsync(token);
                return Fail<object>(CharacterServiceResult.NotFound, request.CommandId);
            }

            var response = Ok<object>(new(), request.CommandId);
            await CompleteReceiptAsync(connection, transaction, request.CommandId, response, token);
            await transaction.CommitAsync(token);

            gameLog?.Enqueue(new GameEventRecord
            {
                EventType = GameEventType.ItemLoss,
                OccurredAtUnixMs = now,
                WorldId = options.WorldId,
                CharacterId = request.CharacterId,
                IntA = item.Value.Code,
                IntB = item.Value.Quantity,
                Detail = "discard",
            });
            return response;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            return FailFromDatabase<object>(exception, nameof(DiscardAsync), request.CommandId);
        }
    }

    private async Task<bool> HoldsLeaseAsync(DbConnection connection, DbTransaction transaction, ItemDiscardRequest request, long now,
        CancellationToken token)
        => await ScalarAsync(connection, transaction,
            "SELECT CharacterId FROM CharacterRuntime"
            + " WHERE CharacterId=@id AND OwnerId=@owner AND OwnerEpoch=@epoch AND LeaseExpiresAtUnixMs>=@now", token,
            ("@id", request.CharacterId), ("@owner", request.OwnerId), ("@epoch", request.OwnerEpoch), ("@now", now)) is not null;

    private async Task<bool> IsEquippedAsync(DbConnection connection, DbTransaction transaction, long characterId, long characterItemId,
        CancellationToken token)
        => await ScalarAsync(connection, transaction,
            "SELECT Slot FROM CharacterEquipment WHERE CharacterId=@id AND CharacterItemId=@item", token,
            ("@id", characterId), ("@item", characterItemId)) is not null;

    /// <summary>버릴 아이템의 코드와 수량을 읽는다. 정상 상태의 내 아이템이 아니면 읽기 도중에 트랜잭션을 되돌리고 null을 돌려준다.</summary>
    private async Task<(int Code, int Quantity)?> ReadOwnedItemOrRollbackAsync(DbConnection connection, DbTransaction transaction,
        ItemDiscardRequest request, CancellationToken token)
    {
        await using var item = Command(connection, transaction,
            "SELECT Code,Quantity FROM CharacterItem WHERE CharacterItemId=@item AND CharacterId=@id AND Status=0");
        Add(item, "@item", request.CharacterItemId);
        Add(item, "@id", request.CharacterId);

        await using var reader = await item.ExecuteReaderAsync(token);
        if (!await reader.ReadAsync(token))
        {
            await transaction.RollbackAsync(token);
            return null;
        }

        return (Convert.ToInt32(reader.GetValue(0)), Convert.ToInt32(reader.GetValue(1)));
    }
}
