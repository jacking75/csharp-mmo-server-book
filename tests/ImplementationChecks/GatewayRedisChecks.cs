using GatewayServer;
using GatewayServer.Redis;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using SharedDiscovery;
using SharedProtocol;
using StackExchange.Redis;

/// <summary>Gateway 가 Redis 에 맡기는 공유 상태(파티·인스턴스 자리·등록소·서명)가 여러 프로세스 사이에서 맞게 도는지 본다.</summary>
internal static class GatewayRedisChecks
{
    // 파티 가입은 읽은 뒤 쓰기 사이에 다른 Gateway가 끼어들 수 있다. 동시에 들어와도 한 명도 잃지 않아야 한다.
    public static async Task VerifyPartyConcurrentJoinAsync()
    {
        using var redis = ConnectionMultiplexer.Connect(LocalRedis.Endpoint);
        var options = new GatewayOptions { GatewayBusKey = "test-gateway-bus" };
        var store = new PartyStore(redis, options, NullLogger<PartyStore>.Instance);
        var worldId = 90_000 + Random.Shared.Next(1000);
        var leader = 9_000_000_000L + Random.Shared.Next(1_000_000);

        for (var round = 0; round < 30; round++)
        {
            var party = store.Create(worldId, leader + round * 10, "leader");
            if (party is null)
            {
                throw new InvalidOperationException("파티 생성 실패.");
            }

            var joiners = Enumerable.Range(1, 3).Select(i => leader + round * 10 + i).ToArray();
            await Task.WhenAll(joiners.Select(id => Task.Run(() => store.Join(party.PartyId, worldId, id, $"member{id}"))));

            var stored = store.Read(party.PartyId);
            if (stored is null || stored.Members.Count != 4)
            {
                throw new InvalidOperationException($"동시 가입 뒤 파티원이 {stored?.Members.Count}명이다(4명이어야 한다).");
            }

            store.Disband(stored);
        }

        Console.WriteLine("Party concurrent join check passed.");
    }

    // Redis에 올라가는 값은 서명이 맞아야 받아들인다.
    public static void VerifyRedisValueSigning()
    {
        var signer = new MessageSigner("key-a");
        var wrapped = signer.Wrap("{\"Kind\":1}");
        if (!signer.TryUnwrap(wrapped, out var payload) || payload != "{\"Kind\":1}")
        {
            throw new InvalidOperationException("서명한 메시지를 풀지 못했다.");
        }

        if (signer.TryUnwrap("{\"Kind\":1}", out _))
        {
            throw new InvalidOperationException("서명 없는 메시지를 받아들였다.");
        }

        if (new MessageSigner("key-b").TryUnwrap(wrapped, out _))
        {
            throw new InvalidOperationException("다른 키로 서명한 메시지를 받아들였다.");
        }

        if (signer.TryUnwrap(wrapped[..^1] + "x", out _))
        {
            throw new InvalidOperationException("변조한 메시지를 받아들였다.");
        }

        Console.WriteLine("Redis value signing check passed.");
    }

    /// <summary>
    /// 인스턴스 자리가 마지막 한 명이 나갈 때 풀리는가.
    ///
    /// 예전에는 TTL(60초)만 자리를 걷어갔다. 그래서 파티가 나온 직후 그 자리는 비어 있는데도 잠겨 있었고,
    /// 자리 수가 적은 인스턴스에서는 그 시간이 그대로 "자리 없음"이 됐다. 여기서 보는 것은 셋이다.
    ///   1. 같은 주인(파티)의 두 사람이 같은 자리를 받는가.
    ///   2. 한 명이 나가도 자리가 남아 있는가 — 남은 사람이 그 안에 있기 때문이다.
    ///   3. 마지막 한 명이 나가면 곧바로 풀려 다음 주인이 그 자리를 받는가.
    /// </summary>
    public static void VerifyInstanceSlotLifecycle()
    {
        using var redis = ConnectionMultiplexer.Connect(LocalRedis.Endpoint);
        var store = new InstanceStore(redis, LoggerFactory.Create(builder => { }).CreateLogger<InstanceStore>());
        // 실제 월드와 겹치지 않는 번호를 쓴다. 검사가 남의 자리를 지우면 안 된다.
        var worldId = 90_000 + Random.Shared.Next(1000);
        const int mapId = 90;
        int[] channels = [1, 2];
        var party = InstanceStore.OwnerOf("party-a", 0);
        var solo = InstanceStore.OwnerOf(string.Empty, 77);

        try
        {
            var first = store.Acquire(worldId, mapId, party, 11, channels);
            var second = store.Acquire(worldId, mapId, party, 12, channels);
            if (first != 1 || second != 1)
            {
                throw new InvalidOperationException($"같은 주인이 다른 자리를 받았다. {first} != {second}");
            }

            if (store.Release(worldId, mapId, first, party, 11))
            {
                throw new InvalidOperationException("아직 한 명이 남아 있는데 자리가 풀렸다.");
            }

            if (redis.GetDatabase().StringGet($"instance-slot:{worldId}:{mapId}:{first}") != party)
            {
                throw new InvalidOperationException("남은 사람이 있는데 자리 주인이 사라졌다.");
            }

            if (!store.Release(worldId, mapId, first, party, 12))
            {
                throw new InvalidOperationException("마지막 한 명이 나갔는데 자리가 풀리지 않았다.");
            }

            if (redis.GetDatabase().KeyExists($"instance-slot:{worldId}:{mapId}:{first}"))
            {
                throw new InvalidOperationException("자리를 반납했는데 Redis 키가 남았다.");
            }

            var reused = store.Acquire(worldId, mapId, solo, 77, channels);
            if (reused != first)
            {
                throw new InvalidOperationException($"풀린 자리를 다음 주인이 받지 못했다. {reused}");
            }
        }
        finally
        {
            var database = redis.GetDatabase();
            foreach (var channelId in channels)
            {
                database.KeyDelete($"instance-slot:{worldId}:{mapId}:{channelId}");
                database.KeyDelete($"instance-members:{worldId}:{mapId}:{channelId}");
            }

            database.KeyDelete($"instance-of:{worldId}:{mapId}:{party}");
            database.KeyDelete($"instance-of:{worldId}:{mapId}:{solo}");
        }

        Console.WriteLine("Instance slot lifecycle check passed.");
    }

    /// <summary>
    /// 등록소가 Redis 한 대에 걸려 있지 않은가.
    ///
    /// 예전에는 그 한 대가 죽으면 새 Gateway 가 라우트를 배우지 못해 <b>증설을 할 수 없었다</b>.
    /// 지금은 등록소 주소를 여러 개 줄 수 있고, 전부에 쓰고 아무 데서나 읽는다.
    ///
    /// 여기서 보는 것은 셋이다.
    ///   1. 한 대가 죽어 있어도 등록과 조회가 된다 — 순서와 상관없이.
    ///   2. 두 대가 모두 살아 있으면 <b>양쪽 모두에</b> 쓰인다(둘째 주소를 주면 함께 확인한다).
    ///   3. 전부 죽으면 빈 목록이다 — 부르는 쪽이 "모른다"로 다룰 수 있어야 한다.
    /// </summary>
    public static void VerifyServiceRegistryRedundancy()
    {
        // 아무도 듣지 않는 포트. 등록소 한 대가 죽어 있는 상황을 이것으로 만든다.
        const string DeadEndpoint = "127.0.0.1:6399";
        var secondary = Environment.GetEnvironmentVariable("MMORPG_REDIS_SECONDARY");
        var worldId = 91_000 + Random.Shared.Next(1000);
        var registration = new ServiceRegistration
        {
            Role = "field", ServiceId = $"registry-check-{worldId}", WorldId = worldId, ChannelId = 1,
            MapIds = [1], HttpBaseUrl = "http://127.0.0.1:1/", TcpHost = "127.0.0.1", TcpPort = 1,
        };
        var loggers = LoggerFactory.Create(builder => { });

        void RunWith(string endpoints, string description, bool expectFound)
        {
            using var connections = ServiceRegistryConnections.Create(endpoints, null!, loggers.CreateLogger("discovery"));
            var registry = new ServiceRegistry(connections, loggers.CreateLogger<ServiceRegistry>());
            registry.Announce(registration);
            var found = registry.Lookup(worldId, "field").Any(entry => entry.ServiceId == registration.ServiceId);
            if (found != expectFound)
            {
                throw new InvalidOperationException($"{description}: expected found={expectFound}, got {found}.");
            }

            registry.Withdraw(registration);
            if (expectFound && registry.Lookup(worldId, "field").Any(entry => entry.ServiceId == registration.ServiceId))
            {
                throw new InvalidOperationException($"{description}: withdraw did not remove the registration.");
            }
        }

        RunWith($"{LocalRedis.Endpoint},{DeadEndpoint}", "live endpoint first", expectFound: true);
        RunWith($"{DeadEndpoint},{LocalRedis.Endpoint}", "dead endpoint first", expectFound: true);
        RunWith(DeadEndpoint, "every endpoint down", expectFound: false);

        if (string.IsNullOrWhiteSpace(secondary))
        {
            Console.WriteLine("Service registry redundancy check passed. Set MMORPG_REDIS_SECONDARY to also verify two live endpoints.");
            return;
        }

        VerifyBothLiveEndpointsReceive(registration, secondary, worldId, loggers);
        Console.WriteLine($"Service registry redundancy check passed. Two live endpoints verified: {LocalRedis.Endpoint}, {secondary}.");
    }

    // 두 대가 모두 살아 있으면 양쪽에 쓰여야 한다. 한쪽만 읽어도 찾아지는지 각각 확인한다.
    private static void VerifyBothLiveEndpointsReceive(ServiceRegistration registration, string secondary, int worldId,
        ILoggerFactory loggers)
    {
        using (var both = ServiceRegistryConnections.Create($"{LocalRedis.Endpoint},{secondary}", null!, loggers.CreateLogger("discovery")))
        {
            new ServiceRegistry(both, loggers.CreateLogger<ServiceRegistry>()).Announce(registration);
        }

        foreach (var endpoint in new[] { LocalRedis.Endpoint, secondary })
        {
            using var single = ServiceRegistryConnections.Create(endpoint, null!, loggers.CreateLogger("discovery"));
            var registry = new ServiceRegistry(single, loggers.CreateLogger<ServiceRegistry>());
            if (!registry.Lookup(worldId, "field").Any(entry => entry.ServiceId == registration.ServiceId))
            {
                throw new InvalidOperationException($"The registration did not reach {endpoint}.");
            }

            registry.Withdraw(registration);
        }
    }
}
