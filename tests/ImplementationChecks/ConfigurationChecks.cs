using CharacterInfoServer;
using DBWorkerServer;
using FieldServer;
using GatewayServer;
using GatewayServer.Field;
using NPCServer;
using SharedProtocol;
using static CheckFixtures;

/// <summary>서버마다 설정 검증이 올바른 값을 받아들이고 틀린 값을 거절하는지 본다.</summary>
internal static class ConfigurationChecks
{
    public static void VerifyServerConfigurationContracts()
    {
        VerifyServerIdentity();
        VerifyGatewayOptions();
        VerifyFieldRouteDiscovery();
        VerifyBackendOptions();
    }

    private static void VerifyServerIdentity()
    {
        var identity = new ServerIdentityOptions
        {
            ServiceId = "field-world-1-map-1",
            Role = "field",
            WorldId = 1,
            InstanceName = "field-map-1"
        };
        identity.Validate("field", true);
        if (new ServerInstance(identity).InstanceId.Length != 32)
        {
            throw new InvalidOperationException("Server instance identifier verification failed.");
        }

        var wrongRoleRejected = false;
        try
        {
            identity.Validate("gateway", true);
        }
        catch (InvalidOperationException)
        {
            wrongRoleRejected = true;
        }

        if (!wrongRoleRejected)
        {
            throw new InvalidOperationException("Service role mismatch was not rejected.");
        }
    }

    private static void VerifyGatewayOptions()
    {
        var gateway = new GatewayOptions
        {
            Port = 32451,
            Redis = LocalRedis.Endpoint,
            WorldId = 1,
            FieldInternalKey = "test-key",
            TicketSigningKey = "test-ticket-signing", OpsBusKey = "test-ops-bus", GatewayBusKey = "test-gateway-bus",
            DbWorkerUrl = "http://127.0.0.1:11801/",
            DbWorkerInternalKey = "test-key",
            FieldAdmissionQueueCapacity = 10,
            FieldAdmissionWorkerCount = 1,
            FieldAdmissionTimeoutSeconds = 3,
            FieldRenewIntervalSeconds = 5,
            AccountLeaseSeconds = 20,
        };
        gateway.Validate();
    }

    // Field 주소는 더 이상 설정에 없다. 표는 등록소가 준 목록으로 갈아 끼운다.
    // 같은 맵이 채널만 다르게 여러 번 나오는 것은 정상이고, 같은 (맵, 채널)을 둘이 주장하면 둘 다 버린다.
    private static void VerifyFieldRouteDiscovery()
    {
        var routeTable = new FieldRouteTable();
        var changed = routeTable.Update(
        [
            new FieldRouteOptions
            {
                MapId = 1, ChannelId = 1, FieldInstanceName = "field-map-1-ch1",
                HttpBaseUrl = "http://127.0.0.1:11600/", TcpHost = "127.0.0.1", TcpPort = 11601
            },
            new FieldRouteOptions
            {
                MapId = 1, ChannelId = 2, FieldInstanceName = "field-map-1-ch2",
                HttpBaseUrl = "http://127.0.0.1:11602/", TcpHost = "127.0.0.1", TcpPort = 11603
            },
            new FieldRouteOptions
            {
                MapId = 2, ChannelId = 1, FieldInstanceName = "field-map-2-ch1",
                HttpBaseUrl = "http://127.0.0.1:11604/", TcpHost = "127.0.0.1", TcpPort = 11605
            },
            new FieldRouteOptions
            {
                MapId = 2, ChannelId = 1, FieldInstanceName = "field-map-2-imposter",
                HttpBaseUrl = "http://127.0.0.1:11606/", TcpHost = "127.0.0.1", TcpPort = 11607
            },
        ]);
        if (!changed || routeTable.Routes.Count != 2 || !routeTable.TryGet(1, 1, out _) || !routeTable.TryGet(1, 2, out _)
            || routeTable.TryGet(2, 1, out _) || !routeTable.ChannelsOf(1).SequenceEqual([1, 2]))
        {
            throw new InvalidOperationException("Field route discovery verification failed.");
        }

        if (routeTable.Update([.. routeTable.Routes]))
        {
            throw new InvalidOperationException("Field route table reported a change when nothing changed.");
        }
    }

    private static void VerifyBackendOptions()
    {
        var field = new FieldOptions
        {
            WorldId = 1, ChannelId = 1, MapId = 1, SpawnX = 1312, SpawnY = 896, MaxCharacters = 32,
            LeaseSeconds = 15, CleanupIntervalSeconds = 1, ServedMapIds = [1], DbWorkerUrl = "http://127.0.0.1:11801/",
            DbWorkerInternalKey = "test-key", SaveIntervalSeconds = 5, GameTcpPort = 11601, Redis = LocalRedis.Endpoint
        };
        field.Validate();

        new DbWorkerOptions
        {
            WorldId = 1,
            AcceptedKeys = TestKeyRing("gateway", "field", "npc", "character-info", "ops"),
            WriterLeaseSeconds = 20,
            Redis = LocalRedis.Endpoint
        }.Validate();

        new CharacterInfoOptions
        {
            AcceptedKeys = TestKeyRing("login", "ops"),
            Worlds = [new CharacterInfoWorldOptions { WorldId = 1, DbWorkerBaseUrl = "http://127.0.0.1:11801/", InternalKey = "test-key" }]
        }.Validate();

        new NpcOptions
        {
            WorldId = 1,
            DbWorkerUrl = "http://127.0.0.1:11801/",
            InternalKey = "test-key",
            AcceptedKeys = TestKeyRing("ops"),
            Redis = LocalRedis.Endpoint,
            ActiveMapIds = [1, 2]
        }.Validate();
    }
}
