using System.Data.Common;
using SharedPersistence;
using SharedProtocol;

namespace DBWorkerServer;

// 런타임 상태(위치·HP 등)와 그것을 쓸 수 있는 writer lease. Field가 입장·주기 저장·퇴장 때 부른다.
public sealed partial class CharacterRepository
{
    public Task<CharacterServiceResponse<RuntimeData>> AcquireAsync(RuntimeAcquireRequest request, CancellationToken token)
        => RetryDatabaseFailureAsync(() => AcquireAttemptAsync(request, token), token);

    private async Task<CharacterServiceResponse<RuntimeData>> AcquireAttemptAsync(RuntimeAcquireRequest request, CancellationToken token)
    {
        if (!ValidRequestId(request.RequestId) || !ValidOwner(request.OwnerId))
        {
            return Fail<RuntimeData>(CharacterServiceResult.InvalidRequest);
        }

        try
        {
            using var writeLease = await DatabaseWriteGate.EnterAsync(dialect.Provider, token);
            var catalog = await EquipmentCatalogAsync(token);
            await using var connection = await connections.OpenAsync("Game", token);
            await using var transaction = await dialect.BeginWriteTransactionAsync(connection, token);

            var now = await dialect.GetDatabaseUnixMillisecondsAsync(connection, transaction, token);
            var expiry = now + options.WriterLeaseSeconds * 1000L;
            var rows = await ExecuteAsync(connection, transaction,
                "UPDATE CharacterRuntime SET OwnerId=@owner, OwnerEpoch=OwnerEpoch+1, LeaseExpiresAtUnixMs=@expiry"
                + " WHERE CharacterId=@id AND (OwnerId IS NULL OR LeaseExpiresAtUnixMs < @now)",
                token, ("@owner", request.OwnerId), ("@expiry", expiry), ("@id", request.CharacterId), ("@now", now));
            if (rows != 1)
            {
                await transaction.RollbackAsync(token);
                return Fail<RuntimeData>(CharacterServiceResult.Busy);
            }

            var data = await RuntimeAsync(connection, transaction, request.CharacterId, token);
            data.Equipment = await EquipmentAsync(connection, transaction, request.CharacterId, catalog, token);

            await transaction.CommitAsync(token);
            return Ok(data, request.RequestId);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            return FailFromDatabase<RuntimeData>(exception, nameof(AcquireAsync), id: request.RequestId);
        }
    }

    public Task<CharacterServiceResponse<RuntimeData>> SaveAsync(RuntimeSaveRequest request, CancellationToken token)
        => RetryDatabaseFailureAsync(() => SaveAttemptAsync(request, token), token);

    private async Task<CharacterServiceResponse<RuntimeData>> SaveAttemptAsync(RuntimeSaveRequest request, CancellationToken token)
    {
        if (!ValidRequestId(request.RequestId) || !ValidOwner(request.OwnerId) || request.MapId <= 0
            || !float.IsFinite(request.PositionX) || !float.IsFinite(request.PositionY) || request.Hp < 0 || request.DeadAtUnixMs < 0)
        {
            return Fail<RuntimeData>(CharacterServiceResult.InvalidRequest);
        }

        try
        {
            using var writeLease = await DatabaseWriteGate.EnterAsync(dialect.Provider, token);
            await using var connection = await connections.OpenAsync("Game", token);
            await using var transaction = await dialect.BeginWriteTransactionAsync(connection, token);

            var payloadHash = Hash(request);
            var existing = await ReceiptAsync<RuntimeData>(connection, transaction, request.RequestId, "runtime-save", payloadHash, token);
            if (existing is not null)
            {
                return existing;
            }

            if (!await ReserveReceiptAsync(connection, transaction, request.RequestId, "runtime-save", payloadHash, token))
            {
                await transaction.RollbackAsync(token);
                return Fail<RuntimeData>(CharacterServiceResult.DatabaseFailure, id: request.RequestId);
            }

            var now = await dialect.GetDatabaseUnixMillisecondsAsync(connection, transaction, token);
            var expiry = now + options.WriterLeaseSeconds * 1000L;
            var rows = await ExecuteAsync(connection, transaction,
                "UPDATE CharacterRuntime SET MapId=@map,PositionX=@x,PositionY=@y,Hp=@hp,DeadAtUnixMs=@dead,"
                + "StateVersion=StateVersion+1,LeaseExpiresAtUnixMs=@expiry"
                + " WHERE CharacterId=@id AND OwnerId=@owner AND OwnerEpoch=@epoch"
                + " AND StateVersion=@version AND LeaseExpiresAtUnixMs>=@now",
                token,
                ("@map", request.MapId), ("@x", request.PositionX), ("@y", request.PositionY), ("@hp", request.Hp),
                ("@dead", request.DeadAtUnixMs), ("@expiry", expiry), ("@id", request.CharacterId), ("@owner", request.OwnerId),
                ("@epoch", request.OwnerEpoch), ("@version", request.ExpectedVersion), ("@now", now));
            if (rows != 1)
            {
                await transaction.RollbackAsync(token);
                return Fail<RuntimeData>(CharacterServiceResult.VersionConflict);
            }

            var data = await RuntimeAsync(connection, transaction, request.CharacterId, token);
            var response = Ok(data, request.RequestId);
            await CompleteReceiptAsync(connection, transaction, request.RequestId, response, token);
            await transaction.CommitAsync(token);
            return response;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            return FailFromDatabase<RuntimeData>(exception, nameof(SaveAsync), id: request.RequestId);
        }
    }

    public async Task<CharacterServiceResponse<object>> ReleaseAsync(RuntimeLeaseRequest request, CancellationToken token)
    {
        try
        {
            using var writeLease = await DatabaseWriteGate.EnterAsync(dialect.Provider, token);
            await using var c = await connections.OpenAsync("Game", token);
            await ExecuteAsync(c, null,
                "UPDATE CharacterRuntime SET OwnerId=NULL, LeaseExpiresAtUnixMs=NULL"
                + " WHERE CharacterId=@id AND OwnerId=@owner AND OwnerEpoch=@epoch",
                token, ("@id", request.CharacterId), ("@owner", request.OwnerId), ("@epoch", request.OwnerEpoch));
            return Ok<object>(new());
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            return FailFromDatabase<object>(exception, nameof(ReleaseAsync), id: request.RequestId);
        }
    }

    private async Task<RuntimeData> RuntimeAsync(DbConnection c, DbTransaction? t, long id, CancellationToken token)
    {
        RuntimeData data;
        await using (var cmd = Command(c, t,
            "SELECT CharacterRuntime.MapId,CharacterRuntime.PositionX,CharacterRuntime.PositionY,CharacterRuntime.StateVersion,"
            + "CharacterRuntime.OwnerEpoch,CharacterRuntime.Hp,CharacterRuntime.DeadAtUnixMs,Character.Level,Character.Exp,Character.Gold"
            + " FROM CharacterRuntime JOIN Character ON Character.CharacterId=CharacterRuntime.CharacterId"
            + " WHERE CharacterRuntime.CharacterId=@id"))
        {
            Add(cmd, "@id", id);
            await using var r = await cmd.ExecuteReaderAsync(token);
            if (!await r.ReadAsync(token))
            {
                throw new InvalidOperationException();
            }

            data = new RuntimeData
            {
                MapId = r.GetInt32(0),
                PositionX = Convert.ToSingle(r.GetValue(1)),
                PositionY = Convert.ToSingle(r.GetValue(2)),
                StateVersion = r.GetInt64(3),
                OwnerEpoch = r.GetInt64(4),
                Hp = Convert.ToInt32(r.GetValue(5)),
                DeadAtUnixMs = Convert.ToInt64(r.GetValue(6)),
                Level = Convert.ToInt32(r.GetValue(7)),
                Exp = Convert.ToInt64(r.GetValue(8)),
                Gold = Convert.ToInt64(r.GetValue(9)),
            };
        }

        await using (var cmd = Command(c, t, "SELECT SkillId FROM CharacterSkill WHERE CharacterId=@id ORDER BY SkillId"))
        {
            Add(cmd, "@id", id);
            await using var r = await cmd.ExecuteReaderAsync(token);
            while (await r.ReadAsync(token))
            {
                data.LearnedSkillIds.Add(Convert.ToInt32(r.GetValue(0)));
            }
        }

        return data;
    }
}
