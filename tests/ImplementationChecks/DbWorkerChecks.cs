using System.Data.Common;
using CharacterInfoServer;
using DBWorkerServer;
using FieldServer;
using FieldServer.World;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using SharedPersistence;
using SharedProtocol;
using StackExchange.Redis;
using static CheckFixtures;

/// <summary>DBWorker 의 멱등 재생·writer 소유권·영수증 보관과, 그 앞단(CharacterInfo 캐시·Field 의 DBWorker 호출)을 본다.</summary>
internal static class DbWorkerChecks
{
    public static async Task VerifyDbWorkerReplayAndOwnershipAsync(string dataDirectory)
    {
        var options = new RelationalDatabaseOptions
        {
            Provider = "Sqlite",
            DataDirectory = dataDirectory,
            Connections = new Dictionary<string, string>
            {
                ["Master"] = "Data Source=master.db;Mode=ReadWrite;Foreign Keys=True;Pooling=False",
                ["Game"] = "Data Source=game-world-1.db;Mode=ReadWrite;Foreign Keys=True;Pooling=False"
            }
        };
        var connections = new RelationalConnectionFactory(Options.Create(options));
        var characters = new CharacterRepository(connections, new SqliteDatabaseDialect(),
            new DbWorkerOptions { WorldId = 1, WriterLeaseSeconds = 5 });

        var characterId = await VerifyCharacterCreateReplayAsync(characters);

        var (firstRuntime, firstSave) = await VerifyRuntimeSaveReplayAsync(characters, characterId);
        await ExpireRuntimeLeaseAsync(connections, characterId);

        const string secondOwner = "field:second";
        var replacement = await VerifyWriterReplacementAsync(characters, characterId, secondOwner, firstRuntime, firstSave);

        var spawns = await VerifyNpcOwnershipAndSpawnsAsync(connections);
        var catalog = await VerifyCombatRewardsAsync(connections, characterId, secondOwner, replacement.OwnerEpoch);
        VerifyFieldNpcLifecycle(catalog, spawns);
    }

    private static async Task<long> VerifyCharacterCreateReplayAsync(CharacterRepository characters)
    {
        var defaults = await characters.DefaultsAsync(CancellationToken.None);
        if (defaults.Result != 0 || defaults.Data is null)
        {
            throw new InvalidOperationException("Character defaults verification failed.");
        }

        var create = new CharacterCreateRequest
        {
            WorldId = 1,
            AccountId = 7001,
            RequestId = Guid.NewGuid().ToString("N"),
            Character = new CharacterCreateData
            {
                Nickname = "Replay",
                Eye = defaults.Data.Eye,
                HairStyle = defaults.Data.HairStyle,
                Mustache = defaults.Data.Mustache,
                Cloak = defaults.Data.Cloak,
                Pants = defaults.Data.Pants,
                Dress = defaults.Data.Dress,
                Armor = defaults.Data.Armor,
                Helmet = defaults.Data.Helmet
            }
        };
        var created = await characters.CreateAsync(create, CancellationToken.None);
        var replayedCreate = await characters.CreateAsync(create, CancellationToken.None);
        if (created.Result != 0 || created.Data <= 0 || replayedCreate.Result != 0 || replayedCreate.Data != created.Data)
        {
            throw new InvalidOperationException("Character create replay verification failed.");
        }

        var conflictingCreate = new CharacterCreateRequest
        {
            WorldId = create.WorldId,
            AccountId = create.AccountId,
            RequestId = create.RequestId,
            Character = new CharacterCreateData
            {
                Nickname = "Conflict", Eye = create.Character.Eye, HairStyle = create.Character.HairStyle,
                Mustache = create.Character.Mustache, Cloak = create.Character.Cloak, Pants = create.Character.Pants,
                Dress = create.Character.Dress, Armor = create.Character.Armor, Helmet = create.Character.Helmet
            }
        };
        if ((await characters.CreateAsync(conflictingCreate, CancellationToken.None)).Result != (int)CharacterServiceResult.RequestConflict)
        {
            throw new InvalidOperationException("Character request conflict verification failed.");
        }

        return created.Data;
    }

    private static async Task<(RuntimeData Runtime, RuntimeSaveRequest Save)> VerifyRuntimeSaveReplayAsync(
        CharacterRepository characters, long characterId)
    {
        var firstOwner = "field:first";
        var acquired = await characters.AcquireAsync(new RuntimeAcquireRequest
        {
            WorldId = 1, CharacterId = characterId, OwnerId = firstOwner, RequestId = Guid.NewGuid().ToString("N")
        }, CancellationToken.None);
        if (acquired.Result != 0 || acquired.Data is null)
        {
            throw new InvalidOperationException("Runtime acquire verification failed.");
        }

        var save = new RuntimeSaveRequest
        {
            WorldId = 1,
            CharacterId = characterId,
            OwnerId = firstOwner,
            OwnerEpoch = acquired.Data.OwnerEpoch,
            ExpectedVersion = acquired.Data.StateVersion,
            MapId = 1,
            PositionX = 1400,
            PositionY = 960,
            RequestId = Guid.NewGuid().ToString("N")
        };
        var saved = await characters.SaveAsync(save, CancellationToken.None);
        var replayedSave = await characters.SaveAsync(save, CancellationToken.None);
        if (saved.Result != 0 || saved.Data is null || replayedSave.Result != 0 || replayedSave.Data is null
            || replayedSave.Data.StateVersion != saved.Data.StateVersion)
        {
            throw new InvalidOperationException("Runtime save replay verification failed.");
        }

        var conflictingSave = new RuntimeSaveRequest
        {
            WorldId = save.WorldId, CharacterId = save.CharacterId, OwnerId = save.OwnerId, OwnerEpoch = save.OwnerEpoch,
            ExpectedVersion = save.ExpectedVersion, MapId = save.MapId, PositionX = save.PositionX + 1, PositionY = save.PositionY,
            RequestId = save.RequestId
        };
        if ((await characters.SaveAsync(conflictingSave, CancellationToken.None)).Result != (int)CharacterServiceResult.RequestConflict)
        {
            throw new InvalidOperationException("Runtime save request conflict verification failed.");
        }

        return (acquired.Data, save);
    }

    private static async Task ExpireRuntimeLeaseAsync(RelationalConnectionFactory connections, long characterId)
    {
        await using var connection = await connections.OpenAsync("Game");
        await using var command = connection.CreateCommand();
        command.CommandText = "UPDATE CharacterRuntime SET LeaseExpiresAtUnixMs=0 WHERE CharacterId=@id";
        var id = command.CreateParameter();
        id.ParameterName = "@id";
        id.Value = characterId;
        command.Parameters.Add(id);
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<RuntimeData> VerifyWriterReplacementAsync(CharacterRepository characters, long characterId,
        string secondOwner, RuntimeData firstRuntime, RuntimeSaveRequest firstSave)
    {
        var replacement = await characters.AcquireAsync(new RuntimeAcquireRequest
        {
            WorldId = 1, CharacterId = characterId, OwnerId = secondOwner, RequestId = Guid.NewGuid().ToString("N")
        }, CancellationToken.None);
        if (replacement.Result != 0 || replacement.Data is null || replacement.Data.OwnerEpoch <= firstRuntime.OwnerEpoch)
        {
            throw new InvalidOperationException("Writer replacement verification failed.");
        }

        var staleSave = new RuntimeSaveRequest
        {
            WorldId = firstSave.WorldId, CharacterId = firstSave.CharacterId,
            OwnerId = firstSave.OwnerId, OwnerEpoch = firstSave.OwnerEpoch, ExpectedVersion = firstSave.ExpectedVersion,
            MapId = firstSave.MapId, PositionX = firstSave.PositionX, PositionY = firstSave.PositionY,
            RequestId = Guid.NewGuid().ToString("N")
        };
        if ((await characters.SaveAsync(staleSave, CancellationToken.None)).Result != (int)CharacterServiceResult.VersionConflict)
        {
            throw new InvalidOperationException("Stale writer save verification failed.");
        }

        return replacement.Data;
    }

    private static async Task<NpcSpawnCatalogData> VerifyNpcOwnershipAndSpawnsAsync(RelationalConnectionFactory connections)
    {
        var npcs = new NpcRepository(connections, new SqliteDatabaseDialect(), new DbWorkerOptions { WorldId = 1, WriterLeaseSeconds = 5 });
        // NPC 소유권은 맵 단위다. 같은 맵은 하나만 잡을 수 있고, 다른 맵은 동시에 잡힌다 —
        // 이 두 가지가 함께 성립해야 NPCServer 여러 대가 맵을 나눠 맡을 수 있다.
        var npcFirst = await npcs.AcquireAsync(new NpcLeaseRequest
        {
            WorldId = 1, MapId = 1, OwnerId = "npc:first", RequestId = Guid.NewGuid().ToString("N")
        }, CancellationToken.None);
        var npcSecond = await npcs.AcquireAsync(new NpcLeaseRequest
        {
            WorldId = 1, MapId = 1, OwnerId = "npc:second", RequestId = Guid.NewGuid().ToString("N")
        }, CancellationToken.None);
        var npcOtherMap = await npcs.AcquireAsync(new NpcLeaseRequest
        {
            WorldId = 1, MapId = 2, OwnerId = "npc:second", RequestId = Guid.NewGuid().ToString("N")
        }, CancellationToken.None);
        if (npcFirst.Result != 0 || npcFirst.Data is null
            || npcSecond.Result != (int)CharacterServiceResult.Busy || npcOtherMap.Result != 0)
        {
            throw new InvalidOperationException("NPC per-map owner verification failed.");
        }

        var npcSaved = await npcs.SaveAsync(new NpcSaveRequest
        {
            WorldId = 1,
            MapId = 1,
            OwnerId = "npc:first",
            OwnerEpoch = npcFirst.Data.OwnerEpoch,
            RequestId = Guid.NewGuid().ToString("N"),
            Npcs = [new NpcStateData { NpcId = 101, PositionX = 336, PositionY = 640, PatrolTarget = 1, ExpectedVersion = 0 }]
        }, CancellationToken.None);
        var npcLoaded = await npcs.LoadAsync(new NpcLeaseRequest
        {
            WorldId = 1, MapId = 1, OwnerId = "npc:first", OwnerEpoch = npcFirst.Data.OwnerEpoch, RequestId = Guid.NewGuid().ToString("N")
        }, CancellationToken.None);
        if (npcSaved.Result != 0 || npcLoaded.Result != 0 || npcLoaded.Data?.Npcs.Single(npc => npc.NpcId == 101).PositionX != 336
            || npcLoaded.Data.Npcs.Any(npc => npc.MapId != 1))
        {
            throw new InvalidOperationException("NPC state restore verification failed.");
        }

        // 활성 맵의 NPC는 Field가 스폰 자료로 직접 만들어 소유한다. 배치 조회에 lease는 필요 없다.
        var spawns = await npcs.SpawnsAsync(new NpcSpawnCatalogRequest { WorldId = 1, MapIds = [1] }, CancellationToken.None);
        if (spawns.Result != 0 || spawns.Data is null || spawns.Data.Npcs.Count == 0
            || spawns.Data.Npcs.Any(npc => npc.MapId != 1 || npc.NpcTypeId <= 0))
        {
            throw new InvalidOperationException("NPC spawn catalog verification failed.");
        }

        return spawns.Data;
    }

    private static async Task<CombatCatalogData> VerifyCombatRewardsAsync(RelationalConnectionFactory connections, long characterId,
        string owner, long ownerEpoch)
    {
        var combatOptions = new DbWorkerOptions { WorldId = 1, InventoryCapacity = 64, Redis = LocalRedis.Endpoint };
        var combat = new CombatRepository(connections, new SqliteDatabaseDialect(), combatOptions,
            new QuestRepository(connections, new SqliteDatabaseDialect(), combatOptions));
        var catalog = await combat.CatalogAsync(CancellationToken.None);
        if (catalog.Result != 0 || catalog.Data is null || catalog.Data.ClassStats.Count == 0
            || catalog.Data.NpcTypes.Count == 0 || catalog.Data.LevelExps.Count == 0)
        {
            throw new InvalidOperationException("Combat catalog verification failed.");
        }

        // 같은 처치(같은 RequestId)를 두 번 보내도 경험치·골드가 한 번만 들어가야 한다.
        var killRequestId = FieldRuntime.KillRequestId(1, 101, 1);
        var itemIds = await new ItemRepository(connections, new SqliteDatabaseDialect(), combatOptions)
            .ReserveAsync(new ItemIdReserveRequest { WorldId = 1, Count = 1 }, CancellationToken.None);
        var reward = new CombatRewardRequest
        {
            WorldId = 1, RequestId = killRequestId, CharacterId = characterId, OwnerId = owner,
            OwnerEpoch = ownerEpoch, ClassCode = 0, Exp = 25, Gold = 3,
            Items = [new ItemGrantData { ItemCode = 3001, NewItemId = itemIds.Data!.First }],
        };
        var firstReward = await combat.RewardAsync(reward, CancellationToken.None);
        var replayedReward = await combat.RewardAsync(reward, CancellationToken.None);
        if (firstReward.Result != 0 || firstReward.Data is null || firstReward.Data.Exp != 25 || firstReward.Data.Gold != 3
            || replayedReward.Result != 0 || replayedReward.Data is null
            || replayedReward.Data.Exp != firstReward.Data.Exp || replayedReward.Data.Gold != firstReward.Data.Gold)
        {
            throw new InvalidOperationException("Kill reward idempotency verification failed.");
        }

        if (killRequestId != FieldRuntime.KillRequestId(1, 101, 1)
            || killRequestId == FieldRuntime.KillRequestId(1, 101, 2)
            || !Guid.TryParseExact(killRequestId, "N", out _))
        {
            throw new InvalidOperationException("Kill request id verification failed.");
        }

        // 레벨업: 이 직업의 1레벨 필요 경험치를 한 번에 넘기면 레벨이 오르고 새 스킬을 배운다.
        var levelUp = await combat.RewardAsync(new CombatRewardRequest
        {
            WorldId = 1, RequestId = FieldRuntime.KillRequestId(1, 102, 1), CharacterId = characterId, OwnerId = owner,
            OwnerEpoch = ownerEpoch, ClassCode = 0, Exp = (int)catalog.Data.LevelExps.Single(level => level.Level == 1).NeedExp, Gold = 0,
        }, CancellationToken.None);
        if (levelUp.Result != 0 || levelUp.Data is null || !levelUp.Data.LeveledUp || levelUp.Data.Level != 2)
        {
            throw new InvalidOperationException("Level up verification failed.");
        }

        return catalog.Data;
    }

    private static void VerifyFieldNpcLifecycle(CombatCatalogData catalog, NpcSpawnCatalogData spawns)
    {
        var fieldClock = new FakeTimeProvider();
        var owned = NewWorld(fieldClock, catalog);
        owned.LoadNpcs(spawns.Npcs);
        if (owned.NpcCount == 0 || owned.LiveNpcsOn(1).Count() != owned.NpcCount)
        {
            throw new InvalidOperationException("Field NPC ownership verification failed.");
        }

        var target = owned.LiveNpcsOn(1).First();
        if (target.TakeDamage(target.Type.MaxHp, fieldClock.GetTimestamp()) != target.Type.MaxHp
            || target.Alive || target.DeathSequence != 1)
        {
            throw new InvalidOperationException("Field NPC death verification failed.");
        }

        if (owned.LiveNpcsOn(1).Any(npc => npc.NpcId == target.NpcId))
        {
            throw new InvalidOperationException("Dead NPC must disappear from the vision set.");
        }

        fieldClock.Advance(TimeSpan.FromMilliseconds(target.Type.RespawnMs));
        target.Tick(fieldClock.GetTimestamp());
        if (!target.Alive || target.Hp != target.Type.MaxHp)
        {
            throw new InvalidOperationException("Field NPC respawn verification failed.");
        }
    }

    /// <summary>
    /// 멱등 영수증이 보관 기간을 넘기면 지워지는가.
    ///
    /// 예전에는 이 표가 무한히 쌓였다. 지우는 절차가 없으면 표가 커지고, 커진 표에서 영수증을 찾는
    /// 질의가 느려지고, 그 질의는 게임 트랜잭션 <b>안</b>에 있다 — 방치의 대가가 그대로 게임에 온다.
    ///
    /// 보는 것은 둘이다. 기간을 넘긴 것은 사라지는가, 그리고 <b>기간 안의 것은 남는가</b>.
    /// 둘째가 없으면 "다 지운다"와 구분되지 않는다.
    /// </summary>
    public static async Task VerifyOperationReceiptRetentionAsync(string dataDirectory)
    {
        var options = new RelationalDatabaseOptions
        {
            Provider = "Sqlite",
            DataDirectory = dataDirectory,
            Connections = new Dictionary<string, string>
            {
                ["Game"] = "Data Source=game-world-1.db;Mode=ReadWrite;Foreign Keys=True;Pooling=False"
            },
        };
        var connections = new RelationalConnectionFactory(Options.Create(options));
        var now = DateTimeOffset.Parse("2026-09-10T00:00:00Z");
        var time = new FakeTimeProvider(now);
        var dbOptions = new DbWorkerOptions
        {
            WorldId = 1, WriterLeaseSeconds = 20, Redis = LocalRedis.Endpoint,
            AcceptedKeys = TestKeyRing("gateway", "field", "npc", "character-info"),
            OperationReceiptRetentionDays = 14,
        };

        var expired = $"expired-{Guid.NewGuid():N}"[..32];
        var recent = $"recent-{Guid.NewGuid():N}"[..32];
        await using (var connection = await connections.OpenAsync("Game", CancellationToken.None))
        {
            await InsertReceiptAsync(connection, expired, now.AddDays(-30).ToUnixTimeMilliseconds());
            await InsertReceiptAsync(connection, recent, now.AddDays(-1).ToUnixTimeMilliseconds());
        }

        var cleanup = new OperationReceiptCleanup(connections, new SqliteDatabaseDialect(), dbOptions, time,
            LoggerFactory.Create(builder => { }).CreateLogger<OperationReceiptCleanup>());
        // 배경 루프가 주기마다 부르는 것과 같은 경로다. 타이머를 기다리지 않고 한 번만 돌린다.
        await cleanup.PruneAsync(CancellationToken.None);

        await using (var connection = await connections.OpenAsync("Game", CancellationToken.None))
        {
            if (await ReceiptExistsAsync(connection, expired))
            {
                throw new InvalidOperationException("보관 기간이 지난 영수증이 남아 있다.");
            }

            if (!await ReceiptExistsAsync(connection, recent))
            {
                throw new InvalidOperationException("보관 기간 안의 영수증이 지워졌다.");
            }
        }

        Console.WriteLine("Operation receipt retention check passed.");
    }

    private static async Task InsertReceiptAsync(DbConnection connection, string requestId, long completedAtUnixMs)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "INSERT INTO OperationReceipt (RequestId,Operation,PayloadHash,ResponseJson,CompletedAtUnixMs)"
            + " VALUES ($id,'check',$hash,'{}',$time)";
        command.Parameters.Add(new SqliteParameter("$id", requestId));
        command.Parameters.Add(new SqliteParameter("$hash", new string('0', 64)));
        command.Parameters.Add(new SqliteParameter("$time", completedAtUnixMs));
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<bool> ReceiptExistsAsync(DbConnection connection, string requestId)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM OperationReceipt WHERE RequestId = $id";
        command.Parameters.Add(new SqliteParameter("$id", requestId));
        return Convert.ToInt64(await command.ExecuteScalarAsync()) > 0;
    }

    public static async Task VerifyCharacterCacheFailureAndRaceAsync()
    {
        var options = new CharacterInfoOptions
        {
            AcceptedKeys = TestKeyRing("login"),
            CacheSeconds = 3,
            Worlds = [new CharacterInfoWorldOptions { WorldId = 1, DbWorkerBaseUrl = "http://worker.test/", InternalKey = "test-key" }]
        };

        await VerifyCharacterListFallsBackWithoutRedisAsync(options);
        await VerifyDeleteInvalidatesInFlightListAsync(options);
    }

    private static async Task VerifyCharacterListFallsBackWithoutRedisAsync(CharacterInfoOptions options)
    {
        using var unavailableRedis = ConnectionMultiplexer.Connect(new ConfigurationOptions
        {
            AbortOnConnectFail = false,
            ConnectTimeout = 100,
            SyncTimeout = 100,
            EndPoints = { "127.0.0.1:1" }
        });
        var service = new CharacterInfoService(
            new DbWorkerClient(new TestHttpClientFactory(new CharacterInfoHandler()), options), options, unavailableRedis);
        var fallback = await service.ListAsync(new CharacterListRequest { WorldId = 1, AccountId = 7010 }, CancellationToken.None);
        if (fallback.Result != 0)
        {
            throw new InvalidOperationException("Character Redis failure fallback verification failed.");
        }
    }

    private static async Task VerifyDeleteInvalidatesInFlightListAsync(CharacterInfoOptions options)
    {
        using var redis = ConnectionMultiplexer.Connect($"{LocalRedis.Endpoint},abortConnect=false,connectTimeout=1000");
        var handler = new CharacterInfoHandler(deferList: true);
        var raceService = new CharacterInfoService(new DbWorkerClient(new TestHttpClientFactory(handler), options), options, redis);
        const long accountId = 7011;
        var cacheKey = $"characters:1:{accountId}:list";
        await redis.GetDatabase().KeyDeleteAsync(cacheKey);

        var list = raceService.ListAsync(new CharacterListRequest { WorldId = 1, AccountId = accountId }, CancellationToken.None);
        await handler.ListRequested.Task.WaitAsync(TimeSpan.FromSeconds(3));
        var deleted = await raceService.DeleteAsync(new CharacterDeleteRequest
        {
            WorldId = 1, AccountId = accountId, CharacterId = 1, NickName = "Race", RequestId = Guid.NewGuid().ToString("N")
        }, CancellationToken.None);
        if (deleted.Result != 0)
        {
            throw new InvalidOperationException($"Character delete race setup failed. Result={deleted.Result}.");
        }

        handler.ReleaseList();
        if ((await list).Result != 0 || (await redis.GetDatabase().StringGetAsync(cacheKey)).HasValue)
        {
            throw new InvalidOperationException("Character cache generation race verification failed.");
        }
    }

    public static void VerifyDbWorkerTimeout()
    {
        using var client = new HttpClient(new NeverCompletingHttpHandler())
        {
            BaseAddress = new Uri("http://worker.test/"),
            Timeout = TimeSpan.FromMilliseconds(100)
        };
        var worker = new FieldServer.Infrastructure.DbWorkerClient(client, new FieldOptions { DbWorkerInternalKey = "test-key" });
        var result = worker.Acquire(new FieldJoinRequest { WorldId = 1, CharacterId = 1 }, "field:timeout", CancellationToken.None);
        if (result.Result != (int)CharacterServiceResult.DatabaseFailure)
        {
            throw new InvalidOperationException("DBWorker timeout failure verification failed.");
        }
    }
}
