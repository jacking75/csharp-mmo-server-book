using System.Data.Common;
using SharedPersistence;
using SharedProtocol;

namespace DBWorkerServer;

// 맵의 NPC 배치와 위치·순찰 상태를 읽고 저장한다. 저장은 그 맵의 임대를 쥔 쪽만 할 수 있다.
public sealed partial class NpcRepository
{
    public async Task<CharacterServiceResponse<NpcLoadData>> LoadAsync(NpcLeaseRequest request, CancellationToken token)
    {
        if (!Valid(request) || request.OwnerEpoch <= 0)
        {
            return Fail<NpcLoadData>(CharacterServiceResult.InvalidRequest);
        }

        try
        {
            await using var c = await connections.OpenAsync("Game", token);
            var owner = await Owner(c, null, request.MapId, token);
            if (owner.OwnerId != request.OwnerId || owner.OwnerEpoch != request.OwnerEpoch)
            {
                return Fail<NpcLoadData>(CharacterServiceResult.OwnershipMismatch);
            }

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
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            return FailFromDatabase<NpcLoadData>(exception, nameof(LoadAsync));
        }
    }

    public Task<CharacterServiceResponse<NpcSaveData>> SaveAsync(NpcSaveRequest request, CancellationToken token)
        => RetryDatabaseFailureAsync(() => SaveAttemptAsync(request, token), token);

    private async Task<CharacterServiceResponse<NpcSaveData>> SaveAttemptAsync(NpcSaveRequest request, CancellationToken token)
    {
        if (!Valid(request) || request.OwnerEpoch <= 0 || request.Npcs.Count is 0 or > 16
            || request.Npcs.Select(x => x.NpcId).Distinct().Count() != request.Npcs.Count
            || request.Npcs.Any(x => x.NpcId <= 0 || !float.IsFinite(x.PositionX)
                || !float.IsFinite(x.PositionY) || x.PatrolTarget > 1))
        {
            return Fail<NpcSaveData>(CharacterServiceResult.InvalidRequest);
        }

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

                var saved = await SaveStateAsync(c, t, npc, token);
                if (saved is null)
                {
                    await t.RollbackAsync(token);
                    return Fail<NpcSaveData>(CharacterServiceResult.VersionConflict);
                }

                result.Npcs.Add(saved);
            }

            await t.CommitAsync(token);
            return Ok(result, request.RequestId);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            return FailFromDatabase<NpcSaveData>(exception, nameof(SaveAsync));
        }
    }

    /// <summary>NPC 상태를 처음이면 넣고, 있으면 버전을 확인하고 고친다. 버전이 어긋나면 null이다.</summary>
    private async Task<NpcStateData?> SaveStateAsync(DbConnection c, DbTransaction t, NpcStateData npc, CancellationToken token)
    {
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
            return null;
        }

        return new NpcStateData
        {
            NpcId = npc.NpcId,
            PositionX = npc.PositionX,
            PositionY = npc.PositionY,
            PatrolTarget = npc.PatrolTarget,
            StateVersion = version,
        };
    }

    /// <summary>
    /// Field가 자기가 맡은 맵의 NPC 배치를 읽는다. lease를 요구하지 않는 읽기 전용 조회다 —
    /// 활성 맵의 NPC는 Field가 메모리에서 소유하므로 여기서 가져가는 것은 스폰 기준 자료뿐이다.
    /// </summary>
    public async Task<CharacterServiceResponse<NpcSpawnCatalogData>> SpawnsAsync(NpcSpawnCatalogRequest request, CancellationToken token)
    {
        if (request.MapIds.Count is 0 or > 32 || request.MapIds.Any(id => id <= 0))
        {
            return Fail<NpcSpawnCatalogData>(CharacterServiceResult.InvalidRequest);
        }

        try
        {
            await using var c = await connections.OpenAsync("Game", token);
            var filter = string.Join(",", request.MapIds.Select(id => id.ToString(System.Globalization.CultureInfo.InvariantCulture)));
            await using var cmd = Cmd(c, null,
                $"SELECT NpcId,MapId,NpcTypeId,SpawnX,SpawnY,PatrolX,PatrolY,MoveSpeed FROM NpcSpawn"
                + $" WHERE Enabled=1 AND MapId IN ({filter}) ORDER BY NpcId");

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
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            return FailFromDatabase<NpcSpawnCatalogData>(exception, nameof(SpawnsAsync));
        }
    }

    // 맵까지 확인한다. 남의 맵 NPC 를 자기 임대로 저장하려는 요청을 여기서 막는다.
    private async Task<bool> Exists(DbConnection c, DbTransaction t, long npcId, int mapId, CancellationToken token)
    {
        await using var cmd = Cmd(c, t, "SELECT 1 FROM NpcSpawn WHERE NpcId=@id AND MapId=@map AND Enabled=1");
        Add(cmd, "@id", npcId);
        Add(cmd, "@map", mapId);
        return await cmd.ExecuteScalarAsync(token) is not null;
    }
}
