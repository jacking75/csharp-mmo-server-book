using System.Data.Common;
using DBWorkerServer;
using Microsoft.Extensions.Options;
using SharedPersistence;
using SharedProtocol;

// 트랜잭션과 writer lease: 롤백·제약, 캐릭터 writer 경쟁·저장 재생·lease 인계, NPC 맵 소유.
internal static partial class DatabaseContractVerification
{
    private static async Task VerifyRollbackAndConstraintsAsync(IRelationalConnectionFactory factory, IDatabaseDialect dialect)
    {
        var q = dialect.QuoteIdentifier;
        await using var connection = await factory.OpenAsync("Game1");
        await using (var transaction = await dialect.BeginWriteTransactionAsync(connection))
        {
            var nickname = $"R{Guid.NewGuid():N}"[..8];
            await ExecuteAsync(connection,
                $"INSERT INTO {q("Character")} ({q("AccountId")},{q("Nickname")},{q("Exp")},{q("Level")},{q("Hp")},{q("Mp")},"
                + $"{q("LocationX")},{q("LocationY")},{q("Gold")}) VALUES (9001,@name,0,1,100,50,1,1,0)",
                transaction, ("@name", nickname));
            await transaction.RollbackAsync();

            var count = await ScalarAsync(connection,
                $"SELECT COUNT(*) FROM {q("Character")} WHERE {q("Nickname")}=@name", ("@name", nickname));
            Require(Convert.ToInt32(count) == 0, "transaction: transaction rollback failed.");
        }

        var foreignKeyRejected = false;
        try
        {
            await ExecuteAsync(connection,
                $"INSERT INTO {q("CharacterLook")} ({q("CharacterId")},{q("Dress")},{q("Pants")},{q("Eye")},{q("HairStyle")},"
                + $"{q("Mustache")},{q("Cloak")},{q("Helmet")},{q("Armor")}) VALUES (-1,1,1,1,1,1,1,1,1)");
        }
        catch (DbException)
        {
            foreignKeyRejected = true;
        }

        Require(foreignKeyRejected, "transaction: foreign key violation was accepted.");

        var invalidFlagRejected = false;
        try
        {
            await ExecuteAsync(connection,
                $"INSERT INTO {q("NpcSpawn")} ({q("NpcId")},{q("MapId")},{q("SpawnX")},{q("SpawnY")},{q("PatrolX")},{q("PatrolY")},"
                + $"{q("MoveSpeed")},{q("Enabled")}) VALUES (9999,1,1,1,1,1,1,2)");
        }
        catch (DbException)
        {
            invalidFlagRejected = true;
        }

        Require(invalidFlagRejected, "constraint: invalid flag was accepted.");
    }

    private static async Task VerifyWriterAndReplayAsync(
        CharacterRepository repository,
        IRelationalConnectionFactory factory,
        IDatabaseDialect dialect,
        long characterId)
    {
        var (acquired, owner) = await AcquireByCompetitionAsync(repository, characterId);
        var (save, saved) = await VerifySaveReplayAsync(repository, characterId, owner, acquired);

        await VerifyEquipmentContractAsync(repository, factory, dialect, characterId, owner, acquired.OwnerEpoch);

        await using var connection = await factory.OpenAsync("Game1");
        var replacement = await VerifyExpiredWriterTakeoverAsync(repository, connection, dialect, save, saved, acquired, owner);
        await VerifySameOwnerReacquireAsync(repository, connection, dialect, save, replacement);
    }

    /// <summary>두 주인이 동시에 writer 를 잡으려 하면 하나만 이긴다. 이긴 쪽의 상태와 주인 이름을 돌려준다.</summary>
    private static async Task<(RuntimeData Acquired, string Owner)> AcquireByCompetitionAsync(CharacterRepository repository,
        long characterId)
    {
        var acquireRequest = new RuntimeAcquireRequest
        {
            WorldId = 1,
            CharacterId = characterId,
            OwnerId = "db03:first",
            RequestId = Guid.NewGuid().ToString("N")
        };
        var competition = await Task.WhenAll(
            repository.AcquireAsync(acquireRequest, CancellationToken.None),
            repository.AcquireAsync(new RuntimeAcquireRequest
            {
                WorldId = 1,
                CharacterId = characterId,
                OwnerId = "db03:competitor",
                RequestId = Guid.NewGuid().ToString("N")
            }, CancellationToken.None));
        Require(competition.Count(result => result.Result == 0) == 1, "writer lease: writer competition did not select one owner.");

        var acquired = competition.Single(result => result.Result == 0).Data!;
        var owner = competition[0].Result == 0 ? "db03:first" : "db03:competitor";
        return (acquired, owner);
    }

    private static async Task<(RuntimeSaveRequest Save, CharacterServiceResponse<RuntimeData> Saved)> VerifySaveReplayAsync(
        CharacterRepository repository, long characterId, string owner, RuntimeData acquired)
    {
        var requestId = Guid.NewGuid().ToString("N");
        var save = new RuntimeSaveRequest
        {
            WorldId = 1,
            CharacterId = characterId,
            OwnerId = owner,
            OwnerEpoch = acquired.OwnerEpoch,
            ExpectedVersion = acquired.StateVersion,
            MapId = 2,
            PositionX = 592,
            PositionY = 640,
            RequestId = requestId
        };
        var concurrentReplay = await Task.WhenAll(
            repository.SaveAsync(save, CancellationToken.None),
            repository.SaveAsync(save, CancellationToken.None));
        Require(concurrentReplay.All(result => result.Result == 0)
                && concurrentReplay.Select(result => result.Data?.StateVersion).Distinct().Count() == 1,
            $"idempotency: concurrent save replay changed the result: "
            + $"{string.Join(',', concurrentReplay.Select(result => $"{result.Result}:{result.Data?.StateVersion}"))}");

        var saved = concurrentReplay[0];
        var replayed = await repository.SaveAsync(save, CancellationToken.None);
        Require(replayed.Result == 0 && saved.Data?.StateVersion == replayed.Data?.StateVersion,
            "idempotency: committed save replay changed the result.");

        var conflict = await repository.SaveAsync(new RuntimeSaveRequest
        {
            WorldId = save.WorldId,
            CharacterId = save.CharacterId,
            OwnerId = save.OwnerId,
            OwnerEpoch = save.OwnerEpoch,
            ExpectedVersion = save.ExpectedVersion,
            MapId = save.MapId,
            PositionX = save.PositionX + 1,
            PositionY = save.PositionY,
            RequestId = save.RequestId
        }, CancellationToken.None);
        Require(conflict.Result == (int)CharacterServiceResult.RequestConflict, "idempotency: request payload conflict was not rejected.");
        return (save, saved);
    }

    /// <summary>lease 가 끝난 writer 는 새 주인에게 밀려나고, 밀려난 쪽의 저장·반납은 현재 주인을 건드리지 못한다.</summary>
    private static async Task<CharacterServiceResponse<RuntimeData>> VerifyExpiredWriterTakeoverAsync(CharacterRepository repository,
        DbConnection connection, IDatabaseDialect dialect, RuntimeSaveRequest save, CharacterServiceResponse<RuntimeData> saved,
        RuntimeData acquired, string owner)
    {
        var q = dialect.QuoteIdentifier;
        var characterId = save.CharacterId;
        await ExecuteAsync(connection,
            $"UPDATE {q("CharacterRuntime")} SET {q("LeaseExpiresAtUnixMs")}=0 WHERE {q("CharacterId")}=@id", ("@id", characterId));
        var replacement = await repository.AcquireAsync(new RuntimeAcquireRequest
        {
            WorldId = 1,
            CharacterId = characterId,
            OwnerId = "db03:replacement",
            RequestId = Guid.NewGuid().ToString("N")
        }, CancellationToken.None);
        Require(replacement.Result == 0 && replacement.Data!.OwnerEpoch > acquired.OwnerEpoch,
            "lease takeover: expired writer was not replaced.");

        var staleSave = await repository.SaveAsync(new RuntimeSaveRequest
        {
            WorldId = save.WorldId,
            CharacterId = save.CharacterId,
            OwnerId = owner,
            OwnerEpoch = acquired.OwnerEpoch,
            ExpectedVersion = saved.Data!.StateVersion,
            MapId = 1,
            PositionX = 100,
            PositionY = 100,
            RequestId = Guid.NewGuid().ToString("N")
        }, CancellationToken.None);
        Require(staleSave.Result == (int)CharacterServiceResult.VersionConflict, "writer lease: stale writer save was accepted.");

        await repository.ReleaseAsync(new RuntimeLeaseRequest
        {
            WorldId = 1,
            CharacterId = characterId,
            OwnerId = owner,
            OwnerEpoch = acquired.OwnerEpoch,
            RequestId = Guid.NewGuid().ToString("N")
        }, CancellationToken.None);
        var ownerAfterStaleRelease = Convert.ToString(await ScalarAsync(connection,
            $"SELECT {q("OwnerId")} FROM {q("CharacterRuntime")} WHERE {q("CharacterId")}=@id", ("@id", characterId)));
        Require(ownerAfterStaleRelease == "db03:replacement", "writer lease: stale release changed the current owner.");
        return replacement;
    }

    // 같은 OwnerId가 시한이 지난 뒤 다시 acquire하면 epoch만 낡은 저장이 남는다(재시작한 Field가 옛 인스턴스의 저장을 거절하는 경우).
    // OwnerId가 달라지는 위 경우와 달리 이 경우는 OwnerEpoch 조건만이 막는다.
    private static async Task VerifySameOwnerReacquireAsync(CharacterRepository repository, DbConnection connection,
        IDatabaseDialect dialect, RuntimeSaveRequest save, CharacterServiceResponse<RuntimeData> replacement)
    {
        var q = dialect.QuoteIdentifier;
        var characterId = save.CharacterId;
        await ExecuteAsync(connection,
            $"UPDATE {q("CharacterRuntime")} SET {q("LeaseExpiresAtUnixMs")}=0 WHERE {q("CharacterId")}=@id", ("@id", characterId));
        var sameOwnerAgain = await repository.AcquireAsync(new RuntimeAcquireRequest
        {
            WorldId = 1,
            CharacterId = characterId,
            OwnerId = "db03:replacement",
            RequestId = Guid.NewGuid().ToString("N")
        }, CancellationToken.None);
        Require(sameOwnerAgain.Result == 0 && sameOwnerAgain.Data!.OwnerEpoch > replacement.Data!.OwnerEpoch,
            "writer lease: same owner re-acquire did not raise the epoch.");

        var staleEpochSave = await repository.SaveAsync(new RuntimeSaveRequest
        {
            WorldId = save.WorldId,
            CharacterId = save.CharacterId,
            OwnerId = "db03:replacement",
            OwnerEpoch = replacement.Data!.OwnerEpoch,
            ExpectedVersion = sameOwnerAgain.Data!.StateVersion,
            MapId = 1,
            PositionX = 100,
            PositionY = 100,
            RequestId = Guid.NewGuid().ToString("N")
        }, CancellationToken.None);
        Require(staleEpochSave.Result == (int)CharacterServiceResult.VersionConflict,
            "writer lease: save with a stale epoch from the same owner was accepted.");
    }

    private static async Task VerifyNpcContractAsync(
        RelationalDatabaseOptions source,
        IDatabaseDialect dialect,
        IRelationalConnectionFactory factory)
    {
        var npcOptions = new RelationalDatabaseOptions
        {
            Provider = source.Provider,
            DataDirectory = source.DataDirectory,
            Connections = new Dictionary<string, string> { ["Game"] = source.Connections["Game1"] }
        };
        var repository = new NpcRepository(
            new RelationalConnectionFactory(Options.Create(npcOptions)),
            dialect,
            new DbWorkerOptions { WorldId = 1, WriterLeaseSeconds = 5 });

        var owner = await repository.AcquireAsync(new NpcLeaseRequest
        {
            WorldId = 1,
            MapId = 1,
            OwnerId = "npc:db03",
            RequestId = Guid.NewGuid().ToString("N")
        }, CancellationToken.None);
        var competitor = await repository.AcquireAsync(new NpcLeaseRequest
        {
            WorldId = 1,
            MapId = 1,
            OwnerId = "npc:competitor",
            RequestId = Guid.NewGuid().ToString("N")
        }, CancellationToken.None);
        Require(owner.Result == 0 && competitor.Result == (int)CharacterServiceResult.Busy, "writer lease: NPC owner competition failed.");

        var failedBatch = await repository.SaveAsync(new NpcSaveRequest
        {
            WorldId = 1,
            MapId = 1,
            OwnerId = "npc:db03",
            OwnerEpoch = owner.Data!.OwnerEpoch,
            RequestId = Guid.NewGuid().ToString("N"),
            Npcs =
            [
                new NpcStateData { NpcId = 101, PositionX = 400, PositionY = 640, PatrolTarget = 1, ExpectedVersion = 0 },
                new NpcStateData { NpcId = 999999, PositionX = 1, PositionY = 1, PatrolTarget = 0, ExpectedVersion = 0 }
            ]
        }, CancellationToken.None);
        Require(failedBatch.Result == (int)CharacterServiceResult.NotFound, "transaction: NPC batch failure was not reported.");

        var q = dialect.QuoteIdentifier;
        await using var connection = await factory.OpenAsync("Game1");
        var count = await ScalarAsync(connection,
            $"SELECT COUNT(*) FROM {q("NpcState")} WHERE {q("NpcId")}=101 AND {q("PositionX")}=400");
        Require(Convert.ToInt32(count) == 0, "transaction: NPC batch failure did not roll back.");
    }
}
