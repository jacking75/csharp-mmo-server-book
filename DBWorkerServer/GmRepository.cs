using System.Data.Common;

using Microsoft.Extensions.Logging.Abstractions;

using SharedPersistence;
using SharedProtocol;

namespace DBWorkerServer;

/// <summary>
/// GM 명령이 Game DB에 닿는 자리. 조회와 지급 둘뿐이다 — 운영 도구의 최소 세트가 그것이기 때문이다.
///
/// 지급은 일반 보상과 같은 규칙을 따른다: 한 트랜잭션, OperationReceipt 멱등 영수증, 인벤토리 상한 확인.
/// GM 경로라고 규칙을 느슨하게 두면 그 경로가 곧 아이템 복사 통로가 된다.
/// </summary>
public sealed partial class GmRepository(IRelationalConnectionFactory connections, IDatabaseDialect dialect, DbWorkerOptions options,
    ILogger<GmRepository>? logger = null, DbWorkerMetrics? metrics = null, GameLogWriter? gameLog = null)
{
    private const string RepositoryName = "gm";
    private readonly ILogger _logger = logger ?? NullLogger<GmRepository>.Instance;
    private readonly DbWorkerMetrics _metrics = metrics ?? new DbWorkerMetrics();

    private static readonly string[] SqlIdentifiers =
    [
        "CompletedAtUnixMs", "CharacterRuntime", "OperationReceipt", "CharacterItem", "CharacterId", "PayloadHash",
        "ResponseJson", "PositionX", "PositionY", "RequestId", "Operation", "Character", "Nickname", "IsDelete",
        "LeaseExpiresAtUnixMs", "MaxStack", "Quantity", "OwnerId", "MapId", "Status", "Level", "Gold", "Code", "Item", "Exp", "Hp",
        "AccountId"
    ];

    public async Task<CharacterServiceResponse<GmCharacterData>> CharacterAsync(GmCharacterRequest request, CancellationToken token)
    {
        if (request.CharacterId <= 0)
        {
            return Fail<GmCharacterData>(CharacterServiceResult.InvalidRequest);
        }

        try
        {
            await using var connection = await connections.OpenAsync("Game", token);
            GmCharacterData data;
            await using (var command = Command(connection, null,
                "SELECT Character.CharacterId,Character.AccountId,Character.Nickname,Character.Level,Character.Exp,Character.Gold,"
                + "CharacterRuntime.MapId,CharacterRuntime.PositionX,CharacterRuntime.PositionY,"
                + "CharacterRuntime.Hp,CharacterRuntime.OwnerId "
                + "FROM Character LEFT JOIN CharacterRuntime ON Character.CharacterId=CharacterRuntime.CharacterId "
                + "WHERE Character.CharacterId=@id AND Character.IsDelete=0"))
            {
                Add(command, "@id", request.CharacterId);
                await using var reader = await command.ExecuteReaderAsync(token);
                if (!await reader.ReadAsync(token))
                {
                    return Fail<GmCharacterData>(CharacterServiceResult.NotFound);
                }

                data = new GmCharacterData
                {
                    CharacterId = Convert.ToInt64(reader.GetValue(0)),
                    AccountId = Convert.ToInt64(reader.GetValue(1)),
                    Nickname = reader.GetString(2),
                    Level = Convert.ToInt32(reader.GetValue(3)),
                    Exp = Convert.ToInt64(reader.GetValue(4)),
                    Gold = Convert.ToInt64(reader.GetValue(5)),
                    MapId = reader.IsDBNull(6) ? 0 : Convert.ToInt32(reader.GetValue(6)),
                    PositionX = reader.IsDBNull(7) ? 0f : Convert.ToSingle(reader.GetValue(7)),
                    PositionY = reader.IsDBNull(8) ? 0f : Convert.ToSingle(reader.GetValue(8)),
                    Hp = reader.IsDBNull(9) ? 0 : Convert.ToInt32(reader.GetValue(9)),
                    OwnerId = reader.IsDBNull(10) ? string.Empty : reader.GetString(10),
                };
            }

            data.ItemCount = Convert.ToInt32(await ScalarAsync(connection, null,
                "SELECT COUNT(*) FROM CharacterItem WHERE CharacterId=@id AND Status=0", token, ("@id", request.CharacterId)));
            return Ok(data);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            return FailFromDatabase<GmCharacterData>(exception, nameof(CharacterAsync));
        }
    }

    public Task<CharacterServiceResponse<object>> GrantItemAsync(GmItemGrantRequest request, CancellationToken token)
        => RetryDatabaseFailureAsync(() => GrantItemAttemptAsync(request, token), token);

    private async Task<CharacterServiceResponse<object>> GrantItemAttemptAsync(GmItemGrantRequest request, CancellationToken token)
    {
        if (!Guid.TryParseExact(request.RequestId, "N", out _) || request.CharacterId <= 0 || request.ItemCode <= 0
            || request.Quantity is < 1 or > 100)
        {
            return Fail<object>(CharacterServiceResult.InvalidRequest, request.RequestId);
        }

        try
        {
            using var writeLease = await DatabaseWriteGate.EnterAsync(dialect.Provider, token);
            var maxStack = await MaxStackAsync(request.ItemCode, token);
            if (maxStack is null)
            {
                return Fail<object>(CharacterServiceResult.NotFound, request.RequestId);
            }

            await using var connection = await connections.OpenAsync("Game", token);
            await using var transaction = await dialect.BeginWriteTransactionAsync(connection, token);

            var payloadHash = Hash(request);
            var existing = await ReceiptAsync<object>(connection, transaction, request.RequestId, "gm-item", payloadHash, token);
            if (existing is not null)
            {
                return existing;
            }

            if (!await ReserveReceiptAsync(connection, transaction, request.RequestId, "gm-item", payloadHash, token))
            {
                await transaction.RollbackAsync(token);
                return Fail<object>(CharacterServiceResult.DatabaseFailure, request.RequestId);
            }

            if (await ScalarAsync(connection, transaction, "SELECT CharacterId FROM Character WHERE CharacterId=@id AND IsDelete=0", token,
                    ("@id", request.CharacterId)) is null)
            {
                await transaction.RollbackAsync(token);
                return Fail<object>(CharacterServiceResult.NotFound, request.RequestId);
            }

            var owned = Convert.ToInt32(await ScalarAsync(connection, transaction,
                "SELECT COUNT(*) FROM CharacterItem WHERE CharacterId=@id AND Status=0", token, ("@id", request.CharacterId)));
            if (owned + Slots(request.Quantity, maxStack.Value) > options.InventoryCapacity)
            {
                await transaction.RollbackAsync(token);
                return Fail<object>(CharacterServiceResult.Busy, request.RequestId);
            }

            await InsertItemStacksAsync(connection, transaction, request, maxStack.Value, token);

            var response = Ok<object>(new(), request.RequestId);
            await CompleteReceiptAsync(connection, transaction, request.RequestId, response, token);
            await transaction.CommitAsync(token);

            LogGrant(request);
            return response;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            return FailFromDatabase<object>(exception, nameof(GrantItemAsync), request.RequestId);
        }
    }

    private async Task InsertItemStacksAsync(DbConnection connection, DbTransaction transaction, GmItemGrantRequest request, int maxStack,
        CancellationToken token)
    {
        var itemId = await ItemIdSequence.ReserveAsync(connection, transaction, dialect, options.WorldId,
            Slots(request.Quantity, maxStack), token);
        for (var remaining = request.Quantity; remaining > 0; itemId++)
        {
            var quantity = Math.Min(remaining, maxStack);
            await ExecuteAsync(connection, transaction,
                "INSERT INTO CharacterItem (CharacterItemId,CharacterId,Code,Quantity) VALUES (@item,@id,@code,@quantity)", token,
                ("@item", itemId), ("@id", request.CharacterId), ("@code", request.ItemCode), ("@quantity", quantity));
            remaining -= quantity;
        }
    }

    private void LogGrant(GmItemGrantRequest request)
    {
        gameLog?.Enqueue(new GameEventRecord
        {
            EventType = GameEventType.ItemGain,
            OccurredAtUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            WorldId = options.WorldId,
            CharacterId = request.CharacterId,
            IntA = request.ItemCode,
            IntB = request.Quantity,
            Detail = "gm_grant",
        });
        _logger.LogInformation("GM item granted. Character={CharacterId} Item={ItemCode} Quantity={Quantity} Reason={Reason}",
            request.CharacterId, request.ItemCode, request.Quantity, request.Reason);
    }

    /// <summary>
    /// 캐릭터의 주인 계정을 바꾼다.
    ///
    /// <b>운영 도구 중에서 가장 조심스러운 것</b>이라 지급과 같은 규칙을 그대로 지킨다 —
    /// 한 트랜잭션, 멱등 영수증, 그리고 조건 검사. 조건은 셋이다.
    ///   * 캐릭터가 있고 지워지지 않았을 것.
    ///   * 지금 주인과 받는 계정이 다를 것.
    ///   * <b>접속 중이 아닐 것.</b> 접속 중에 주인을 바꾸면 Field 가 들고 있는 사본과 DB 가 갈라지고,
    ///     그 캐릭터가 나갈 때 옛 계정으로 저장된다. 판정은 writer lease 로 한다 —
    ///     그 lease 를 쥔 프로세스가 있다는 것이 곧 "지금 누군가 들고 있다"이다.
    /// </summary>
    public Task<CharacterServiceResponse<object>> TransferCharacterAsync(GmCharacterTransferRequest request, CancellationToken token)
        => RetryDatabaseFailureAsync(() => TransferCharacterAttemptAsync(request, token), token);

    private async Task<CharacterServiceResponse<object>> TransferCharacterAttemptAsync(GmCharacterTransferRequest request,
        CancellationToken token)
    {
        if (!Guid.TryParseExact(request.RequestId, "N", out _) || request.CharacterId <= 0 || request.TargetAccountId <= 0)
        {
            return Fail<object>(CharacterServiceResult.InvalidRequest, request.RequestId);
        }

        try
        {
            using var writeLease = await DatabaseWriteGate.EnterAsync(dialect.Provider, token);
            await using var connection = await connections.OpenAsync("Game", token);
            await using var transaction = await dialect.BeginWriteTransactionAsync(connection, token);

            var payloadHash = Hash(request);
            var existing = await ReceiptAsync<object>(connection, transaction, request.RequestId, "gm-transfer", payloadHash, token);
            if (existing is not null)
            {
                return existing;
            }

            if (!await ReserveReceiptAsync(connection, transaction, request.RequestId, "gm-transfer", payloadHash, token))
            {
                await transaction.RollbackAsync(token);
                return Fail<object>(CharacterServiceResult.DatabaseFailure, request.RequestId);
            }

            var owner = await ScalarAsync(connection, transaction,
                "SELECT AccountId FROM Character WHERE CharacterId=@id AND IsDelete=0", token, ("@id", request.CharacterId));
            if (owner is null)
            {
                await transaction.RollbackAsync(token);
                return Fail<object>(CharacterServiceResult.NotFound, request.RequestId);
            }

            if (Convert.ToInt64(owner) == request.TargetAccountId)
            {
                await transaction.RollbackAsync(token);
                return Fail<object>(CharacterServiceResult.InvalidRequest, request.RequestId);
            }

            if (await IsHeldAsync(connection, transaction, request.CharacterId, token))
            {
                await transaction.RollbackAsync(token);
                return Fail<object>(CharacterServiceResult.Busy, request.RequestId);
            }

            await ExecuteAsync(connection, transaction, "UPDATE Character SET AccountId=@account WHERE CharacterId=@id", token,
                ("@account", request.TargetAccountId), ("@id", request.CharacterId));

            var response = Ok<object>(new(), request.RequestId);
            await CompleteReceiptAsync(connection, transaction, request.RequestId, response, token);
            await transaction.CommitAsync(token);

            _logger.LogInformation(
                "GM character transferred. Character={CharacterId} From={FromAccountId} To={ToAccountId} Reason={Reason}",
                request.CharacterId, Convert.ToInt64(owner), request.TargetAccountId, request.Reason);
            return response;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            return FailFromDatabase<object>(exception, nameof(TransferCharacterAsync), request.RequestId);
        }
    }

    /// <summary>만료되지 않은 writer lease를 쥔 프로세스가 있으면, 즉 지금 접속 중이면 true다.</summary>
    private async Task<bool> IsHeldAsync(DbConnection connection, DbTransaction transaction, long characterId, CancellationToken token)
    {
        var now = await dialect.GetDatabaseUnixMillisecondsAsync(connection, transaction, token);
        var heldBy = await ScalarAsync(connection, transaction,
            "SELECT OwnerId FROM CharacterRuntime WHERE CharacterId=@id AND LeaseExpiresAtUnixMs>=@now", token,
            ("@id", characterId), ("@now", now));
        return heldBy is not null and not DBNull && !string.IsNullOrEmpty(heldBy.ToString());
    }

    /// <summary>수량을 스택 상한으로 나눠 몇 칸을 차지하는지 센다.</summary>
    private static int Slots(int quantity, int maxStack) => (quantity + maxStack - 1) / maxStack;

    private async Task<int?> MaxStackAsync(int itemCode, CancellationToken token)
    {
        await using var connection = await connections.OpenReadAsync("Master", token);
        var value = await ScalarAsync(connection, null, "SELECT MaxStack FROM Item WHERE Code=@code", token, ("@code", itemCode));
        return value is null ? null : Convert.ToInt32(value);
    }
}
