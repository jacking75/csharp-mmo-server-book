using System.Data.Common;
using Microsoft.Extensions.Logging.Abstractions;
using SharedPersistence;
using SharedProtocol;

namespace DBWorkerServer;

public sealed partial class NpcRepository(
    IRelationalConnectionFactory connections,
    IDatabaseDialect dialect,
    DbWorkerOptions options,
    ILogger<NpcRepository>? logger = null,
    DbWorkerMetrics? metrics = null)
{
    private const string RepositoryName = "npc";
    private readonly ILogger _logger = logger ?? NullLogger<NpcRepository>.Instance;
    private readonly DbWorkerMetrics _metrics = metrics ?? new DbWorkerMetrics();

    private static readonly string[] SqlIdentifiers =
    [
        "NpcMapLease", "LeaseExpiresAtUnixMs", "StateVersion", "PatrolTarget", "PositionX", "PositionY",
        "OwnerEpoch", "OwnerId", "MoveSpeed", "PatrolX", "PatrolY", "SpawnX", "SpawnY", "Enabled",
        "NpcSpawn", "NpcState", "NpcTypeId", "NpcId", "MapId", "Id"
    ];

    public Task<CharacterServiceResponse<NpcOwnerData>> AcquireAsync(NpcLeaseRequest request, CancellationToken token)
        => RetryDatabaseFailureAsync(() => AcquireAttemptAsync(request, token), token);

    private async Task<CharacterServiceResponse<NpcOwnerData>> AcquireAttemptAsync(NpcLeaseRequest request, CancellationToken token)
    {
        if (!Valid(request))
        {
            return Fail<NpcOwnerData>(CharacterServiceResult.InvalidRequest);
        }

        try
        {
            using var writeLease = await DatabaseWriteGate.EnterAsync(dialect.Provider, token);
            await using var c = await connections.OpenAsync("Game", token);
            await using var t = await dialect.BeginWriteTransactionAsync(c, token);

            var now = await dialect.GetDatabaseUnixMillisecondsAsync(c, t, token);
            var expiry = now + options.WriterLeaseSeconds * 1000L;

            // 맵마다 행 하나다. 첫 요청이 그 행을 만들고, 그 뒤로는 임대 만료만 다툰다.
            await Execute(c, t,
                "INSERT INTO NpcMapLease (MapId,OwnerEpoch) SELECT @map,0 WHERE NOT EXISTS (SELECT 1 FROM NpcMapLease WHERE MapId=@map)",
                token, ("@map", request.MapId));
            var rows = await Execute(c, t,
                "UPDATE NpcMapLease SET OwnerId=@owner,OwnerEpoch=OwnerEpoch+1,LeaseExpiresAtUnixMs=@expiry"
                + " WHERE MapId=@map AND (OwnerId IS NULL OR LeaseExpiresAtUnixMs < @now)",
                token, ("@map", request.MapId), ("@owner", request.OwnerId), ("@expiry", expiry), ("@now", now));
            if (rows != 1)
            {
                await t.RollbackAsync(token);
                return Fail<NpcOwnerData>(CharacterServiceResult.Busy);
            }

            var owner = await Owner(c, t, request.MapId, token);
            await t.CommitAsync(token);
            return Ok(owner, request.RequestId);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            return FailFromDatabase<NpcOwnerData>(exception, nameof(AcquireAsync));
        }
    }

    public async Task<CharacterServiceResponse<NpcOwnerData>> RenewAsync(NpcLeaseRequest request, CancellationToken token)
    {
        if (!Valid(request) || request.OwnerEpoch <= 0)
        {
            return Fail<NpcOwnerData>(CharacterServiceResult.InvalidRequest);
        }

        try
        {
            using var writeLease = await DatabaseWriteGate.EnterAsync(dialect.Provider, token);
            await using var c = await connections.OpenAsync("Game", token);

            var now = await dialect.GetDatabaseUnixMillisecondsAsync(c, null, token);
            var rows = await Execute(c, null,
                "UPDATE NpcMapLease SET LeaseExpiresAtUnixMs=@expiry"
                + " WHERE MapId=@map AND OwnerId=@owner AND OwnerEpoch=@epoch AND LeaseExpiresAtUnixMs>=@now",
                token, ("@expiry", now + options.WriterLeaseSeconds * 1000L), ("@map", request.MapId),
                ("@owner", request.OwnerId), ("@epoch", request.OwnerEpoch), ("@now", now));

            return rows == 1
                ? Ok(new NpcOwnerData { OwnerId = request.OwnerId, OwnerEpoch = request.OwnerEpoch }, request.RequestId)
                : Fail<NpcOwnerData>(CharacterServiceResult.OwnershipMismatch);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            return FailFromDatabase<NpcOwnerData>(exception, nameof(RenewAsync));
        }
    }

    public async Task<CharacterServiceResponse<object>> ReleaseAsync(NpcLeaseRequest request, CancellationToken token)
    {
        try
        {
            using var writeLease = await DatabaseWriteGate.EnterAsync(dialect.Provider, token);
            await using var c = await connections.OpenAsync("Game", token);
            await Execute(c, null,
                "UPDATE NpcMapLease SET OwnerId=NULL,LeaseExpiresAtUnixMs=NULL WHERE MapId=@map AND OwnerId=@owner AND OwnerEpoch=@epoch",
                token, ("@map", request.MapId), ("@owner", request.OwnerId), ("@epoch", request.OwnerEpoch));
            return Ok<object>(new(), request.RequestId);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            return FailFromDatabase<object>(exception, nameof(ReleaseAsync));
        }
    }

    public async Task<CharacterServiceResponse<NpcOwnerData>> OwnerAsync(int mapId, CancellationToken token)
    {
        try
        {
            await using var c = await connections.OpenAsync("Game", token);
            return Ok(await Owner(c, null, mapId, token));
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            return FailFromDatabase<NpcOwnerData>(exception, nameof(OwnerAsync));
        }
    }

    private static bool Valid(NpcLeaseRequest request)
        => request.WorldId > 0 && request.MapId > 0 && Guid.TryParseExact(request.RequestId, "N", out _)
            && !string.IsNullOrWhiteSpace(request.OwnerId) && request.OwnerId.Length <= 96;

    private static bool Valid(NpcSaveRequest request)
        => request.WorldId > 0 && request.MapId > 0 && Guid.TryParseExact(request.RequestId, "N", out _)
            && !string.IsNullOrWhiteSpace(request.OwnerId) && request.OwnerId.Length <= 96;

    private async Task<NpcOwnerData> Owner(DbConnection c, DbTransaction? t, int mapId, CancellationToken token)
    {
        await using var cmd = Cmd(c, t, "SELECT OwnerId,OwnerEpoch FROM NpcMapLease WHERE MapId=@map");
        Add(cmd, "@map", mapId);

        await using var reader = await cmd.ExecuteReaderAsync(token);
        if (!await reader.ReadAsync(token))
        {
            return new();
        }

        return new NpcOwnerData
        {
            OwnerId = reader.IsDBNull(0) ? string.Empty : reader.GetString(0),
            OwnerEpoch = reader.GetInt64(1),
        };
    }
}
