using DBWorkerServer;
using FieldServer;
using FieldServer.Infrastructure;
using FieldServer.World;
using MemoryPack;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using SharedProtocol;
using SharedWorld;

/// <summary>Field 입장 등록·맵 자료·시야·DB 줄·전이 취소처럼 FieldServer 런타임이 지켜야 하는 규칙을 본다.</summary>
internal static class FieldChecks
{
    public static void VerifyAdmissionRegistry()
    {
        var options = new FieldOptions
        {
            WorldId = 1, ChannelId = 1, MapId = 1, SpawnX = 1312, SpawnY = 896,
            MaxCharacters = 1, LeaseSeconds = 15, CleanupIntervalSeconds = 1,
        };
        var registry = new AdmissionRegistry(options, TimeProvider.System);

        var first = new FieldJoinRequest
        {
            GatewayInstanceId = Guid.NewGuid().ToString("N"), AdmissionId = Guid.NewGuid().ToString("N"),
            AccountId = 1, CharacterId = 10, NickName = "First", WorldId = 1, ChannelId = 1,
        };
        if (registry.Join(first).Result != 0 || registry.Join(first).Result != 0 || registry.Count != 1)
        {
            throw new InvalidOperationException("Field admission idempotency verification failed.");
        }

        var duplicate = new FieldJoinRequest
        {
            GatewayInstanceId = first.GatewayInstanceId, AdmissionId = Guid.NewGuid().ToString("N"),
            AccountId = 1, CharacterId = 11, NickName = "Second", WorldId = 1, ChannelId = 1,
        };
        if (registry.Join(duplicate).Result != (int)FieldAdmissionResult.AlreadyAdmitted)
        {
            throw new InvalidOperationException("Field duplicate admission verification failed.");
        }

        var renew = registry.Renew(first.GatewayInstanceId, [first.AdmissionId, duplicate.AdmissionId]);
        if (renew.RenewedAdmissionIds.Count != 1 || renew.MissingAdmissionIds.Count != 1)
        {
            throw new InvalidOperationException("Field renewal verification failed.");
        }

        registry.Leave(first.GatewayInstanceId, first.AdmissionId);
        registry.Leave(first.GatewayInstanceId, first.AdmissionId);
        if (registry.Count != 0)
        {
            throw new InvalidOperationException("Field leave idempotency verification failed.");
        }
    }

    // 시간에 걸린 규칙은 실제로 기다리지 않고 FakeTimeProvider로 시계를 밀어 경계 시점을 그대로 확인한다.
    // 버프·쿨다운 만료 경계는 tests/UnitTests가 본다. 여기는 Field 입장 lease만 본다.
    public static void VerifyInjectedClock()
    {
        var time = new FakeTimeProvider();

        // 입장 lease는 LeaseSeconds가 지나야 회수된다.
        var options = new FieldOptions
        {
            WorldId = 1, ChannelId = 1, MapId = 1, SpawnX = 1312, SpawnY = 896,
            MaxCharacters = 1, LeaseSeconds = 15, CleanupIntervalSeconds = 1,
        };
        var registry = new AdmissionRegistry(options, time);
        var join = new FieldJoinRequest
        {
            GatewayInstanceId = Guid.NewGuid().ToString("N"), AdmissionId = Guid.NewGuid().ToString("N"),
            AccountId = 2, CharacterId = 20, NickName = "Lease", WorldId = 1, ChannelId = 1,
        };
        if (registry.Join(join).Result != 0 || registry.Count != 1)
        {
            throw new InvalidOperationException("lease 검증 준비에 실패했다.");
        }

        time.Advance(TimeSpan.FromSeconds(options.LeaseSeconds - 1));
        if (registry.TakeExpired().Count != 0 || registry.Count != 1)
        {
            throw new InvalidOperationException("lease가 만료 전에 회수됐다.");
        }

        time.Advance(TimeSpan.FromSeconds(1));
        if (registry.TakeExpired().Count != 1 || registry.Count != 0)
        {
            throw new InvalidOperationException("lease가 만료된 뒤에도 남아 있다.");
        }
    }

    // 맵 자료가 서로 이어지는지 확인한다. 통행 판정 자체(IsWalkable)와 이동 적분은 tests/UnitTests가 본다.
    public static void VerifyMapRoutes()
    {
        if (!MapCatalog.TryGetPortal(1, 2180, 1284, out var portal)
            || portal.TargetMapId != 2
            || !MapCatalog.IsWalkable(portal.TargetMapId, portal.TargetX, portal.TargetY))
        {
            throw new InvalidOperationException("Field portal route verification failed.");
        }

        // 두 맵의 기본 Spawn과 포털 왕복이 모두 걸을 수 있는 칸인지 확인한다. 도착 칸이 다시 포털이면 무한 전이가 된다.
        foreach (var mapId in new[] { 1, 2 })
        {
            if (!MapCatalog.TryGet(mapId, out var map) || !MapCatalog.IsWalkable(mapId, map.SpawnX, map.SpawnY))
            {
                throw new InvalidOperationException("Map spawn verification failed.");
            }

            foreach (var route in map.Portals)
            {
                if (!MapCatalog.IsWalkable(mapId, route.X, route.Y)
                    || !MapCatalog.IsWalkable(route.TargetMapId, route.TargetX, route.TargetY)
                    || MapCatalog.TryGetPortal(route.TargetMapId, route.TargetX, route.TargetY, out _))
                {
                    throw new InvalidOperationException("Map portal round trip verification failed.");
                }
            }
        }
    }

    // 한 FieldServer가 맵을 여러 개 담아도 시야에는 자기 맵의 플레이어만 들어와야 한다.
    // AOI가 들어오면서 맵 필터는 별도 조건이 아니라 공간 격자의 성질이 됐다 — 섹터 키에 MapId가 들어 있다.
    public static void VerifyMapScopedSnapshot()
    {
        var options = new FieldOptions
        {
            WorldId = 1, ChannelId = 1, MapId = 1, SpawnX = 1312, SpawnY = 896, MaxCharacters = 32,
            LeaseSeconds = 15, CleanupIntervalSeconds = 1, ServedMapIds = [1, 2], DbWorkerUrl = "http://127.0.0.1:11801/",
            DbWorkerInternalKey = "test-key", SaveIntervalSeconds = 5, GameTcpPort = 11601, Redis = LocalRedis.Endpoint
        };
        options.Validate();

        var world = CheckFixtures.NewWorld(new FakeTimeProvider());
        foreach (var mapId in options.ServedMapIds)
        {
            if (!MapCatalog.TryGet(mapId, out var map))
            {
                throw new InvalidOperationException("맵 자료 조회에 실패했다.");
            }

            var admission = new FieldJoinRequest
            {
                GatewayInstanceId = Guid.NewGuid().ToString("N"), AdmissionId = Guid.NewGuid().ToString("N"), SessionId = $"map-{mapId}",
                AccountId = mapId, CharacterId = mapId, NickName = $"Map{mapId}", WorldId = 1, ChannelId = 1, MapId = mapId
            };
            if (!world.TryAdd(admission, new RuntimeData { MapId = mapId, PositionX = map.SpawnX, PositionY = map.SpawnY }))
            {
                throw new InvalidOperationException("맵별 캐릭터 추가에 실패했다.");
            }
        }

        var visiblePlayers = new HashSet<long>();
        var visibleNpcs = new HashSet<long>();
        foreach (var mapId in options.ServedMapIds)
        {
            if (!world.TryGetByCharacter(mapId, out var viewer))
            {
                throw new InvalidOperationException("맵별 캐릭터 조회에 실패했다.");
            }

            world.CollectVisible(viewer, options.AoiRadius, visiblePlayers, visibleNpcs);
            if (visiblePlayers.Count != 1 || !visiblePlayers.Contains(mapId))
            {
                throw new InvalidOperationException("시야 맵 필터 검증에 실패했다.");
            }
        }
    }

    public static async Task VerifyBoundedQueuesAndTransferCancellationAsync()
    {
        VerifyDbRequestLimiter();

        var options = new FieldOptions
        {
            WorldId = 1,
            ChannelId = 1,
            MapId = 1,
            ServedMapIds = [1],
            SpawnX = 1312,
            SpawnY = 896,
            MaxCharacters = 32,
            LeaseSeconds = 15,
            CleanupIntervalSeconds = 1,
            SaveIntervalSeconds = 5,
            DbWorkerUrl = "http://worker.test/",
            DbWorkerInternalKey = "test-key",
            GameTcpPort = 33451,
        };
        using var http = new HttpClient(new DelayedHttpHandler()) { BaseAddress = new Uri(options.DbWorkerUrl) };

        await VerifyLaneOverflowAndAdmissionAsync(http, options);
        await VerifyTransferCancellationAndQueueOwnershipAsync(http, options);
    }

    private static void VerifyDbRequestLimiter()
    {
        var limiter = new DbRequestLimiter(2);
        if (!limiter.TryEnter(out var firstLease) || !limiter.TryEnter(out var secondLease)
            || limiter.TryEnter(out var rejectedLease))
        {
            throw new InvalidOperationException("DBWorker concurrency limit verification failed.");
        }

        rejectedLease.Dispose();
        firstLease.Dispose();
        if (!limiter.TryEnter(out var replacementLease))
        {
            throw new InvalidOperationException("DBWorker concurrency slot was not released.");
        }

        replacementLease.Dispose();
        secondLease.Dispose();
    }

    private static async Task VerifyLaneOverflowAndAdmissionAsync(HttpClient http, FieldOptions options)
    {
        // DB 스레드는 결과를 로직 큐에 넣는다. 여기서는 로직 스레드 대신 검사가 큐를 직접 비운다.
        var logic = new LogicQueue();
        void DrainLogic()
        {
            while (logic.TryTake(out var work))
            {
                work();
            }
        }

        var processor = new DbOperationProcessor(
            new DbWorkerClient(http, options), logic, options, NullLogger<DbOperationProcessor>.Instance);
        var overflow = FillEveryLaneUntilOverflow(processor);

        // 가득 찬 줄은 맡기지 않고 그 자리에서 "결과 모름"을 큐에 넣는다. DB 스레드를 시작하기 전이라 다른 결과는 아직 없다.
        DrainLogic();
        foreach (var lane in new[] { "admission", "save", "content" })
        {
            if (overflow.GetValueOrDefault(lane) != (int)CharacterServiceResult.Overloaded)
            {
                throw new InvalidOperationException($"Field {lane} lane overflow was not rejected immediately.");
            }
        }

        await processor.StartAsync(CancellationToken.None);
        var admitted = false;
        processor.Acquire(new FieldJoinRequest { WorldId = 1, CharacterId = 1000 }, "queue:admission", _ => admitted = true);
        var admissionDeadline = DateTime.UtcNow.AddSeconds(1);
        while (!admitted && DateTime.UtcNow < admissionDeadline)
        {
            DrainLogic();
            await Task.Delay(10);
        }

        if (!admitted)
        {
            throw new InvalidOperationException("Field admission did not pass while the save lane was full.");
        }

        // 멈추면 붙잡혀 있던 저장·콘텐츠 요청이 취소되고 DB 스레드가 끝난다.
        await processor.StopAsync(CancellationToken.None);
    }

    /// <summary>입장·저장·콘텐츠 줄을 정원만큼 채운 뒤 하나씩 더 넣는다. 넘친 요청의 결과는 돌려준 표에 남는다.</summary>
    private static Dictionary<string, int> FillEveryLaneUntilOverflow(DbOperationProcessor processor)
    {
        var overflow = new Dictionary<string, int>();
        for (var index = 0; index < 64; index++)
        {
            processor.Acquire(new FieldJoinRequest { WorldId = 1, CharacterId = index + 1 }, $"queue:{index}", _ => { });
        }

        processor.Acquire(new FieldJoinRequest { WorldId = 1, CharacterId = 999 }, "queue:overflow",
            response => overflow["admission"] = response.Result);

        for (var index = 0; index < 256; index++)
        {
            var save = new PlayerSave(1, index + 1, $"save:{index}", 1, 1, 1, 1312, 896, 100, 0, Guid.NewGuid().ToString("N"));
            processor.Save(save, DbLane.Save, _ => { });
        }

        var overflowSave = new PlayerSave(1, 999, "save:overflow", 1, 1, 1, 1312, 896, 100, 0, Guid.NewGuid().ToString("N"));
        processor.Save(overflowSave, DbLane.Save, response => overflow["save"] = response.Result);

        for (var index = 0; index < 128; index++)
        {
            processor.LoadEquipment(1, index + 1, _ => { });
        }

        processor.LoadEquipment(1, 999, response => overflow["content"] = response.Result);
        return overflow;
    }

    private static async Task VerifyTransferCancellationAndQueueOwnershipAsync(HttpClient http, FieldOptions options)
    {
        // 큐 항목 수명은 실전 기본값(5초) 그대로 두고, 기다리는 대신 시계를 민다.
        var time = new FakeTimeProvider();
        var registry = new AdmissionRegistry(options, time);
        var world = CheckFixtures.NewWorld(time);
        var admission = new FieldJoinRequest
        {
            GatewayInstanceId = Guid.NewGuid().ToString("N"),
            SessionId = "transfer-session",
            AdmissionId = Guid.NewGuid().ToString("N"),
            AccountId = 1,
            CharacterId = 1,
            NickName = "Transfer",
            WorldId = 1,
            ChannelId = 1,
            MapId = 1,
            RouteEpoch = 7
        };
        if (!world.TryAdd(admission, new RuntimeData { MapId = 1, PositionX = 1312, PositionY = 896 })
            || !world.TryGet(admission.AdmissionId, out var player)
            || !player.BeginTransfer())
        {
            throw new InvalidOperationException("Transfer cancellation setup failed.");
        }

        // 로직 스레드를 실제로 띄운다. DB 스레드는 띄우지 않는다 — 이 검사는 DB 왕복이 없는 경로만 본다.
        var runtimeLogic = new LogicQueue();
        var runtimeProcessor = new DbOperationProcessor(
            new DbWorkerClient(http, options), runtimeLogic, options, NullLogger<DbOperationProcessor>.Instance);
        var runtime = new FieldRuntime(registry, world, new AoiPublisher(world, options), new SkillCatalog(), new StatCatalog(),
            new NpcTypeCatalog(), runtimeProcessor, runtimeLogic, options, time, NullLogger<FieldRuntime>.Instance);
        await runtime.StartAsync(CancellationToken.None);
        try
        {
            var cancelled = await runtime.CancelTransferAsync(new FieldTransferCommitRequest
            {
                TransferId = Guid.NewGuid().ToString("N"),
                GatewayInstanceId = admission.GatewayInstanceId,
                SessionId = admission.SessionId,
                AdmissionId = admission.AdmissionId,
                RouteEpoch = admission.RouteEpoch
            }, CancellationToken.None);
            if (!cancelled || player.Transferring)
            {
                throw new InvalidOperationException("Prepared transfer failure did not resume the source player.");
            }

            await VerifyOutboundQueueOwnershipAsync(runtime, admission, time, options);
        }
        finally
        {
            await runtime.StopAsync(CancellationToken.None);
        }
    }

    // 주인 Gateway는 자기 패킷을 가져가고, 남의 Gateway 소유 항목은 수명이 지나면 버려져 큐가 0으로 수렴해야 한다.
    // 게임 루프가 매 주기 시야 패킷도 함께 만들어 두므로, 여기서는 응답 패킷만 골라 센다.
    private static async Task VerifyOutboundQueueOwnershipAsync(FieldRuntime runtime, FieldJoinRequest admission,
        FakeTimeProvider time, FieldOptions options)
    {
        var inventoryRequest = MemoryPackSerializer.Serialize(new EquipmentInventoryRequest());
        PacketHeader.Write(inventoryRequest, PacketId.EquipmentInventoryRequest);
        void QueueInventoryRequest() => runtime.QueueClientPacket(
            admission.GatewayInstanceId, admission.SessionId, admission.AdmissionId, admission.RouteEpoch, inventoryRequest);

        QueueInventoryRequest();
        if (CountResponses(await runtime.TakeOutboundAsync(admission.GatewayInstanceId, CancellationToken.None)) != 1)
        {
            throw new InvalidOperationException("주인 Gateway가 자기 패킷을 가져가지 못했다.");
        }

        var departedGateway = Guid.NewGuid().ToString("N");
        QueueInventoryRequest();
        if (CountResponses(await runtime.TakeOutboundAsync(departedGateway, CancellationToken.None)) != 0)
        {
            throw new InvalidOperationException("다른 Gateway가 남의 패킷을 가져갔다.");
        }

        var droppedBefore = runtime.DroppedQueueItems;
        time.Advance(TimeSpan.FromMilliseconds(options.DeferredItemLifetimeMs + 1));
        await runtime.TakeOutboundAsync(departedGateway, CancellationToken.None);
        if (runtime.DroppedQueueItems <= droppedBefore
            || CountResponses(await runtime.TakeOutboundAsync(admission.GatewayInstanceId, CancellationToken.None)) != 0)
        {
            throw new InvalidOperationException("수명이 지난 큐 항목이 버려지지 않았다.");
        }
    }

    // 시야 패킷은 게임 루프가 주기마다 만들어 넣는다. 큐 소유권 검증에서 세고 싶은 것은 요청에 대한 응답뿐이다.
    private static int CountResponses(FieldOutbound outbound) => outbound.Packets.Count(packet =>
        (PacketId)PacketHeader.ReadId(packet.Buffer.AsSpan(0, packet.Length))
            is not (PacketId.EntityEnter or PacketId.EntityDelta or PacketId.EntityLeave));
}
