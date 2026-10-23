using System.Data.Common;
using Microsoft.Extensions.Logging.Abstractions;
using SharedObservability;
using SharedPersistence;
using SharedProtocol;

namespace DBWorkerServer;

public sealed class NpcRepository(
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
        if (!Valid(request)) return Fail<NpcOwnerData>(CharacterServiceResult.InvalidRequest);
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
                "UPDATE NpcMapLease SET OwnerId=@owner,OwnerEpoch=OwnerEpoch+1,LeaseExpiresAtUnixMs=@expiry WHERE MapId=@map AND (OwnerId IS NULL OR LeaseExpiresAtUnixMs < @now)",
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
        catch (OperationCanceledException) { throw; }
        catch (Exception exception) { return FailFromDatabase<NpcOwnerData>(exception, nameof(AcquireAsync)); }
    }

    public async Task<CharacterServiceResponse<NpcOwnerData>> RenewAsync(NpcLeaseRequest request, CancellationToken token)
    {
        if (!Valid(request) || request.OwnerEpoch <= 0) return Fail<NpcOwnerData>(CharacterServiceResult.InvalidRequest);
        try
        {
            using var writeLease = await DatabaseWriteGate.EnterAsync(dialect.Provider, token);
            await using var c = await connections.OpenAsync("Game", token);
            var now = await dialect.GetDatabaseUnixMillisecondsAsync(c, null, token);
            var rows = await Execute(c, null,
                "UPDATE NpcMapLease SET LeaseExpiresAtUnixMs=@expiry WHERE MapId=@map AND OwnerId=@owner AND OwnerEpoch=@epoch AND LeaseExpiresAtUnixMs>=@now",
                token, ("@expiry", now + options.WriterLeaseSeconds * 1000L), ("@map", request.MapId),
                ("@owner", request.OwnerId), ("@epoch", request.OwnerEpoch), ("@now", now));
            return rows == 1
                ? Ok(new NpcOwnerData { OwnerId = request.OwnerId, OwnerEpoch = request.OwnerEpoch }, request.RequestId)
                : Fail<NpcOwnerData>(CharacterServiceResult.OwnershipMismatch);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception exception) { return FailFromDatabase<NpcOwnerData>(exception, nameof(RenewAsync)); }
    }

    public async Task<CharacterServiceResponse<NpcLoadData>> LoadAsync(NpcLeaseRequest request, CancellationToken token)
    {
        if (!Valid(request) || request.OwnerEpoch <= 0) return Fail<NpcLoadData>(CharacterServiceResult.InvalidRequest);
        try
        {
            await using var c = await connections.OpenAsync("Game", token);
            var owner = await Owner(c, null, request.MapId, token);
            if (owner.OwnerId != request.OwnerId || owner.OwnerEpoch != request.OwnerEpoch)
                return Fail<NpcLoadData>(CharacterServiceResult.OwnershipMismatch);

            await using var cmd = Cmd(c, null,
                "SELECT s.NpcId,s.MapId,s.SpawnX,s.SpawnY,s.PatrolX,s.PatrolY,s.MoveSpeed,"
                + "COALESCE(t.PositionX,s.SpawnX),COALESCE(t.PositionY,s.SpawnY),COALESCE(t.PatrolTarget,1),"
                + "COALESCE(t.StateVersion,0),s.NpcTypeId FROM NpcSpawn s LEFT JOIN NpcState t ON t.NpcId=s.NpcId "
                + "WHERE s.Enabled=1 AND s.MapId=@map");
            Add(cmd, "@map", request.MapId);
            await using var reader = await cmd.ExecuteReaderAsync(token);
            var data = new NpcLoadData { OwnerEpoch = owner.OwnerEpoch };
            while (await reader.ReadAsync(token))
            {
                data.Npcs.Add(new NpcSpawnData
                {
                    NpcId = reader.GetInt64(0),
                    MapId = reader.GetInt32(1),
                    SpawnX = Convert.ToSingle(reader.GetValue(2)),
                    SpawnY = Convert.ToSingle(reader.GetValue(3)),
                    PatrolX = Convert.ToSingle(reader.GetValue(4)),
                    PatrolY = Convert.ToSingle(reader.GetValue(5)),
                    MoveSpeed = Convert.ToSingle(reader.GetValue(6)),
                    PositionX = Convert.ToSingle(reader.GetValue(7)),
                    PositionY = Convert.ToSingle(reader.GetValue(8)),
                    PatrolTarget = Convert.ToByte(reader.GetValue(9)),
                    StateVersion = reader.GetInt64(10),
                    NpcTypeId = Convert.ToInt32(reader.GetValue(11)),
                });
            }

            return Ok(data, request.RequestId);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception exception) { return FailFromDatabase<NpcLoadData>(exception, nameof(LoadAsync)); }
    }

    public Task<CharacterServiceResponse<NpcSaveData>> SaveAsync(NpcSaveRequest request, CancellationToken token)
        => RetryDatabaseFailureAsync(() => SaveAttemptAsync(request, token), token);

    private async Task<CharacterServiceResponse<NpcSaveData>> SaveAttemptAsync(NpcSaveRequest request, CancellationToken token)
    {
        if (!Valid(request) || request.OwnerEpoch <= 0 || request.Npcs.Count is 0 or > 16
            || request.Npcs.Select(x => x.NpcId).Distinct().Count() != request.Npcs.Count
            || request.Npcs.Any(x => x.NpcId <= 0 || !float.IsFinite(x.PositionX)
                || !float.IsFinite(x.PositionY) || x.PatrolTarget > 1))
            return Fail<NpcSaveData>(CharacterServiceResult.InvalidRequest);
        try
        {
            using var writeLease = await DatabaseWriteGate.EnterAsync(dialect.Provider, token);
            await using var c = await connections.OpenAsync("Game", token);
            await using var t = await dialect.BeginWriteTransactionAsync(c, token);
            var owner = await Owner(c, t, request.MapId, token);
            if (owner.OwnerId != request.OwnerId || owner.OwnerEpoch != request.OwnerEpoch)
            {
                await t.RollbackAsync(token);
                return Fail<NpcSaveData>(CharacterServiceResult.OwnershipMismatch);
            }

            var result = new NpcSaveData();
            foreach (var npc in request.Npcs)
            {
                if (!await Exists(c, t, npc.NpcId, request.MapId, token))
                {
                    await t.RollbackAsync(token);
                    return Fail<NpcSaveData>(CharacterServiceResult.NotFound);
                }

                var inserted = await Execute(c, t,
                    "INSERT INTO NpcState (NpcId,PositionX,PositionY,PatrolTarget,StateVersion) "
                    + "SELECT @id,@x,@y,@target,0 WHERE NOT EXISTS (SELECT 1 FROM NpcState WHERE NpcId=@id)",
                    token, ("@id", npc.NpcId), ("@x", npc.PositionX), ("@y", npc.PositionY), ("@target", npc.PatrolTarget));
                var version = inserted == 1 ? 0 : npc.ExpectedVersion + 1;
                var rows = inserted == 1
                    ? 1
                    : await Execute(c, t,
                        "UPDATE NpcState SET PositionX=@x,PositionY=@y,PatrolTarget=@target,StateVersion=StateVersion+1 "
                        + "WHERE NpcId=@id AND StateVersion=@version",
                        token, ("@id", npc.NpcId), ("@x", npc.PositionX), ("@y", npc.PositionY),
                        ("@target", npc.PatrolTarget), ("@version", npc.ExpectedVersion));
                if (rows != 1)
                {
                    await t.RollbackAsync(token);
                    return Fail<NpcSaveData>(CharacterServiceResult.VersionConflict);
                }

                result.Npcs.Add(new NpcStateData
                {
                    NpcId = npc.NpcId,
                    PositionX = npc.PositionX,
                    PositionY = npc.PositionY,
                    PatrolTarget = npc.PatrolTarget,
                    StateVersion = version,
                });
            }

            await t.CommitAsync(token);
            return Ok(result, request.RequestId);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception exception) { return FailFromDatabase<NpcSaveData>(exception, nameof(SaveAsync)); }
    }

    /// <summary>
    /// Field가 자기가 맡은 맵의 NPC 배치를 읽는다. lease를 요구하지 않는 읽기 전용 조회다 —
    /// 활성 맵의 NPC는 Field가 메모리에서 소유하므로 여기서 가져가는 것은 스폰 기준 자료뿐이다.
    /// </summary>
    public async Task<CharacterServiceResponse<NpcSpawnCatalogData>> SpawnsAsync(NpcSpawnCatalogRequest request, CancellationToken token)
    {
        if (request.MapIds.Count is 0 or > 32 || request.MapIds.Any(id => id <= 0)) return Fail<NpcSpawnCatalogData>(CharacterServiceResult.InvalidRequest);
        try
        {
            await using var c = await connections.OpenAsync("Game", token);
            var filter = string.Join(",", request.MapIds.Select(id => id.ToString(System.Globalization.CultureInfo.InvariantCulture)));
            await using var cmd = Cmd(c, null, $"SELECT NpcId,MapId,NpcTypeId,SpawnX,SpawnY,PatrolX,PatrolY,MoveSpeed FROM NpcSpawn WHERE Enabled=1 AND MapId IN ({filter}) ORDER BY NpcId");
            await using var reader = await cmd.ExecuteReaderAsync(token);
            var data = new NpcSpawnCatalogData();
            while (await reader.ReadAsync(token))
            {
                data.Npcs.Add(new NpcSpawnData
                {
                    NpcId = reader.GetInt64(0),
                    MapId = Convert.ToInt32(reader.GetValue(1)),
                    NpcTypeId = Convert.ToInt32(reader.GetValue(2)),
                    SpawnX = Convert.ToSingle(reader.GetValue(3)),
                    SpawnY = Convert.ToSingle(reader.GetValue(4)),
                    PatrolX = Convert.ToSingle(reader.GetValue(5)),
                    PatrolY = Convert.ToSingle(reader.GetValue(6)),
                    MoveSpeed = Convert.ToSingle(reader.GetValue(7)),
                });
            }

            return Ok(data, request.WorldId.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception exception) { return FailFromDatabase<NpcSpawnCatalogData>(exception, nameof(SpawnsAsync)); }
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
        catch (OperationCanceledException) { throw; }
        catch (Exception exception) { return FailFromDatabase<object>(exception, nameof(ReleaseAsync)); }
    }

    public async Task<CharacterServiceResponse<NpcOwnerData>> OwnerAsync(int mapId, CancellationToken token)
    {
        try
        {
            await using var c = await connections.OpenAsync("Game", token);
            return Ok(await Owner(c, null, mapId, token));
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception exception) { return FailFromDatabase<NpcOwnerData>(exception, nameof(OwnerAsync)); }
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
        if (!await reader.ReadAsync(token)) return new();
        return new NpcOwnerData
        {
            OwnerId = reader.IsDBNull(0) ? string.Empty : reader.GetString(0),
            OwnerEpoch = reader.GetInt64(1),
        };
    }
    // 맵까지 확인한다. 남의 맵 NPC 를 자기 임대로 저장하려는 요청을 여기서 막는다.
    private async Task<bool> Exists(DbConnection c, DbTransaction t, long npcId, int mapId, CancellationToken token)
    {
        await using var cmd = Cmd(c, t, "SELECT 1 FROM NpcSpawn WHERE NpcId=@id AND MapId=@map AND Enabled=1");
        Add(cmd, "@id", npcId);
        Add(cmd, "@map", mapId);
        return await cmd.ExecuteScalarAsync(token) is not null;
    }

    private DbCommand Cmd(DbConnection c, DbTransaction? t, string sql)
    {
        var cmd = c.CreateCommand();
        cmd.Transaction = t;
        cmd.CommandText = SqlIdentifierQuoter.Quote(sql, dialect, SqlIdentifiers);
        return cmd;
    }

    private async Task<int> Execute(DbConnection c, DbTransaction? t, string sql, CancellationToken token,
        params (string, object)[] parameters)
    {
        await using var cmd = Cmd(c, t, sql);
        foreach (var (name, value) in parameters) Add(cmd, name, value);
        return await cmd.ExecuteNonQueryAsync(token);
    }

    private static void Add(DbCommand command, string name, object value)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.Value = value;
        command.Parameters.Add(parameter);
    }

    private async Task<CharacterServiceResponse<T>> RetryDatabaseFailureAsync<T>(
        Func<Task<CharacterServiceResponse<T>>> action, CancellationToken token)
    {
        CharacterServiceResponse<T>? last = null;
        for (var attempt = 1; attempt <= 3; attempt++)
        {
            token.ThrowIfCancellationRequested();
            last = await action();
            if (last.Result != (int)CharacterServiceResult.DatabaseFailure || attempt == 3) return last;
            _metrics.TransactionRetried(RepositoryName);
            await Task.Delay(RetryDelay(attempt), token);
        }

        return last!;
    }

    /// <summary>지수 백오프 + 지터. 같은 순간에 실패한 요청들이 한꺼번에 다시 몰리지 않게 한다.</summary>
    private static TimeSpan RetryDelay(int attempt) => TimeSpan.FromMilliseconds(20 * (1 << (attempt - 1)) + Random.Shared.Next(0, 20));

    /// <summary>DB 예외를 분류해 로그로 남긴다. 중복키는 다시 걸어도 같은 결과이므로 재시도 대상인 DatabaseFailure로 뭉개지 않는다.</summary>
    private CharacterServiceResponse<T> FailFromDatabase<T>(Exception exception, string operation)
    {
        var kind = dialect.Classify(exception);
        _metrics.DatabaseError(RepositoryName, kind);
        if (LogThrottle.Shared.TryPass($"db:NpcRepository:{operation}:{kind}", out var suppressed))
            _logger.LogError(exception, "[NpcRepository.{Operation}] Database exception. Kind: {Kind} Suppressed: {Suppressed}", operation, kind, suppressed);
        return Fail<T>(kind == DatabaseErrorKind.DuplicateKey ? CharacterServiceResult.RequestConflict : CharacterServiceResult.DatabaseFailure);
    }
    private static CharacterServiceResponse<T> Ok<T>(T data, string id = "")
        => new() { Result = 0, Data = data, RequestId = id };

    private static CharacterServiceResponse<T> Fail<T>(CharacterServiceResult error)
        => new() { Result = (int)error };
}
