// 여기는 외부 의존(DB·Redis·HTTP·자식 프로세스)이 필요한 통합 검증을 둔다.
// 외부 의존 없이 도는 순수 로직은 tests/UnitTests에 있으므로 새 순수 로직 검증은 그쪽에 추가한다.
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using MemoryPack;
using LoginServer.Application;
using LoginServer.Domain;
using LoginServer.Infrastructure.Database;
using LoginServer.Infrastructure.MasterData;
using SharedProtocol;
using SharedPersistence;
using DatabaseMigrator;
using System.Diagnostics;
using FieldServer;
using FieldServer.World;
using SharedWorld;
using GatewayServer;
using GatewayServer.Field;
using DBWorkerServer;
using CharacterInfoServer;
using NPCServer;
using StackExchange.Redis;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using PlayerSave = FieldServer.Infrastructure.PlayerSave;

var databasePath = Path.Combine(Path.GetTempPath(), $"shared-persistence-{Guid.NewGuid():N}.db");
var requestedProvider = GetArgument(args, "--provider", "Sqlite");

// 통과한 검사를 센다. 조용히 건너뛴 검사가 있어도 종료 코드는 0이므로, 건수가 기대와 다르면 실패시킨다.
// 검사를 더하거나 빼면 아래 ExpectedSteps 도 함께 고친다.
const int ExpectedSteps = 16;
var passedSteps = new List<string>();
void Step(string name, Action check) { check(); passedSteps.Add(name); }
async Task StepAsync(string name, Func<Task> check) { await check(); passedSteps.Add(name); }

await DatabaseContractVerification.RunAsync(requestedProvider, includeRedis: !args.Contains("--database-only", StringComparer.Ordinal));
if (args.Contains("--database-only", StringComparer.Ordinal)) return;

if (!requestedProvider.Equals("Sqlite", StringComparison.OrdinalIgnoreCase))
{
    Console.WriteLine($"SharedPersistence {requestedProvider} contract checks passed.");
    return;
}

try
{
    Step(nameof(VerifySharedProtocol), VerifySharedProtocol);
    Step(nameof(VerifyFieldRuntimeContracts), VerifyFieldRuntimeContracts);
    Step(nameof(VerifyAdmissionRegistry), VerifyAdmissionRegistry);
    Step(nameof(VerifyMapRoutes), VerifyMapRoutes);
    Step(nameof(VerifyMapScopedSnapshot), VerifyMapScopedSnapshot);
    Step(nameof(VerifyInjectedClock), VerifyInjectedClock);
    Step(nameof(VerifyServerConfigurationContracts), VerifyServerConfigurationContracts);
    await StepAsync(nameof(VerifyBoundedQueuesAndTransferCancellationAsync), VerifyBoundedQueuesAndTransferCancellationAsync);
    Step(nameof(VerifyInstanceSlotLifecycle), VerifyInstanceSlotLifecycle);
    Step(nameof(VerifyServiceRegistryRedundancy), VerifyServiceRegistryRedundancy);
    await StepAsync(nameof(VerifyPartyConcurrentJoinAsync), VerifyPartyConcurrentJoinAsync);
    Step(nameof(VerifyRedisValueSigning), VerifyRedisValueSigning);

    var invalidProviderRejected = false;
    try
    {
        _ = new RelationalConnectionFactory(Options.Create(new RelationalDatabaseOptions { Provider = "Unknown" }));
    }
    catch (InvalidOperationException)
    {
        invalidProviderRejected = true;
    }

    if (!invalidProviderRejected)
    {
        throw new InvalidOperationException("미등록 Provider가 거절되지 않았다.");
    }

    await File.WriteAllBytesAsync(databasePath, []);
    var options = new RelationalDatabaseOptions
    {
        Provider = "Sqlite",
        DataDirectory = Path.GetDirectoryName(databasePath),
        Connections = new Dictionary<string, string>
        {
            ["Probe"] = $"Data Source={Path.GetFileName(databasePath)};Mode=ReadWrite;Foreign Keys=True;Pooling=False"
        }
    };
    var factory = new RelationalConnectionFactory(Options.Create(options));

    await using (var connection = await factory.OpenAsync("Probe"))
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "CREATE TABLE Probe (Id INTEGER PRIMARY KEY, Value TEXT NOT NULL);";
        await command.ExecuteNonQueryAsync();
        command.CommandText = "INSERT INTO Probe (Value) VALUES ('ok');";
        await command.ExecuteNonQueryAsync();
        command.CommandText = "SELECT COUNT(*) FROM Probe;";
        var count = Convert.ToInt32(await command.ExecuteScalarAsync());
        if (count != 1)
        {
            throw new InvalidOperationException("Sqlite 기본 CRUD 검증에 실패했다.");
        }
    }

    var developmentDirectory = Path.Combine(Path.GetTempPath(), $"database-setup-{Guid.NewGuid():N}");
    try
    {
        await CreateLegacyGameDatabaseAsync(developmentDirectory);
        await RunDatabaseSetupAsync(developmentDirectory);
        var developmentOptions = new RelationalDatabaseOptions
        {
            Provider = "Sqlite",
            DataDirectory = developmentDirectory,
            Connections = new Dictionary<string, string>
            {
                ["Master"] = "Data Source=master.db;Mode=ReadWrite;Foreign Keys=True;Pooling=False",
                ["GameWorld1"] = "Data Source=game-world-1.db;Mode=ReadWrite;Foreign Keys=True;Pooling=False"
            }
        };
        var developmentFactory = new RelationalConnectionFactory(Options.Create(developmentOptions));
        await using (var masterConnection = await developmentFactory.OpenAsync("Master"))
        {
            await using var command = masterConnection.CreateCommand();
            command.CommandText = "SELECT COUNT(*) FROM World;";
            if (Convert.ToInt32(await command.ExecuteScalarAsync()) != 2)
            {
                throw new InvalidOperationException("개발 월드 fixture 검증에 실패했다.");
            }

            command.CommandText = "SELECT COUNT(*) FROM CharacterBasicLook;";
            if (Convert.ToInt32(await command.ExecuteScalarAsync()) != 11)
            {
                throw new InvalidOperationException("개발 기본 외형 fixture 검증에 실패했다.");
            }

            // skills.json의 스킬 10개가 Master DB에 들어가야 한다.
            command.CommandText = "SELECT COUNT(*) FROM Skill;";
            if (Convert.ToInt32(await command.ExecuteScalarAsync()) != 10)
            {
                throw new InvalidOperationException("개발 스킬 fixture 검증에 실패했다.");
            }

            // 스킬 값을 손으로 바꿔 두고, 아래에서 파이프라인을 다시 돌려 CSV 값으로 되돌아오는지 확인한다.
            // 예전에는 반대였다 — 이미 있는 행은 건드리지 않았고, 그래서 기획자가 CSV를 고쳐도 반영되지 않았다.
            command.CommandText = "UPDATE Skill SET Power = 999, CooldownMs = 500 WHERE SkillId = 1001;";
            await command.ExecuteNonQueryAsync();
        }

        await using (var gameConnection = await developmentFactory.OpenAsync("GameWorld1"))
        {
            await using var command = gameConnection.CreateCommand();
            command.CommandText = "SELECT BodyType, ClassCode FROM Character WHERE Nickname = 'Legacy';";
            await using (var reader = await command.ExecuteReaderAsync())
            {
                if (!await reader.ReadAsync() || reader.GetInt32(0) != 0 || reader.GetInt32(1) != 0)
                    throw new InvalidOperationException("기존 캐릭터의 체형·클래스 기본값 migration에 실패했다.");
            }
            command.CommandText = "SELECT COUNT(*) FROM CharacterEquipment WHERE CharacterId = (SELECT CharacterId FROM Character WHERE Nickname = 'Legacy') AND CharacterItemId IS NULL AND Version = 0;";
            if (Convert.ToInt32(await command.ExecuteScalarAsync()) != 7)
                throw new InvalidOperationException("기존 캐릭터의 장비 슬롯 migration에 실패했다.");
            // 0001만 올려 둔 예전 DB가 사다리 끝까지 올라와야 한다. 개수는 카탈로그에서 세므로
            // 마이그레이션을 더해도 이 검증이 깨지지 않는다.
            var expectedMigrations = MigrationCatalog.Load(RepositoryPaths.FindRoot(), DatabaseProvider.Sqlite, "game").Count;
            command.CommandText = "SELECT COUNT(*) FROM SchemaMigration;";
            if (Convert.ToInt32(await command.ExecuteScalarAsync()) != expectedMigrations)
                throw new InvalidOperationException("SQLite Game 스키마 버전 migration에 실패했다.");

            // 월드 1: 마을 7마리, 수련장 2마리, 서리늪 4마리, 동굴 3마리다.
            command.CommandText = "SELECT COUNT(*) FROM NpcSpawn;";
            if (Convert.ToInt32(await command.ExecuteScalarAsync()) != 16)
            {
                throw new InvalidOperationException("개발 NPC 배치 자료 검증에 실패했다.");
            }

            // 맵 자료가 바뀌어도 NPC가 막힌 칸에 갇히지 않는지 확인한다.
            command.CommandText = "SELECT MapId, SpawnX, SpawnY, PatrolX, PatrolY FROM NpcSpawn;";
            await using (var reader = await command.ExecuteReaderAsync())
            {
                while (await reader.ReadAsync())
                {
                    var npcMapId = reader.GetInt32(0);
                    if (!MapCatalog.IsWalkable(npcMapId, (float)reader.GetDouble(1), (float)reader.GetDouble(2))
                        || !MapCatalog.IsWalkable(npcMapId, (float)reader.GetDouble(3), (float)reader.GetDouble(4)))
                        throw new InvalidOperationException("NPC 고정 배치가 걸을 수 없는 칸이다.");
                }
            }

            command.CommandText = "INSERT INTO Character (AccountId, Nickname, Exp, Level, Hp, Mp, LocationX, LocationY, Gold, ChannelNum, IsStatus, IsDelete) VALUES (99, 'KeepMe', 0, 1, 100, 50, 128, 128, 0, 1, 0, 0);";
            await command.ExecuteNonQueryAsync();
        }

        await RunDatabaseSetupAsync(developmentDirectory);
        await using (var gameConnection = await developmentFactory.OpenAsync("GameWorld1"))
        {
            await using var command = gameConnection.CreateCommand();
            command.CommandText = "SELECT COUNT(*) FROM Character WHERE Nickname = 'KeepMe';";
            if (Convert.ToInt32(await command.ExecuteScalarAsync()) != 1)
            {
                throw new InvalidOperationException("SQLite 초기화 재실행이 사용자 캐릭터를 보존하지 못했다.");
            }
        }

        await using (var masterConnection = await developmentFactory.OpenAsync("Master"))
        {
            await using var command = masterConnection.CreateCommand();
            // 기획 자료의 주인은 CSV다. 손으로 바꾼 값은 다음 반영에서 사라지는 것이 맞다.
            command.CommandText = "SELECT Power, CooldownMs FROM Skill WHERE SkillId = 1001;";
            await using var reader = await command.ExecuteReaderAsync();
            if (!await reader.ReadAsync() || reader.GetInt32(0) == 999 || reader.GetInt32(1) == 500)
            {
                throw new InvalidOperationException("파이프라인 재실행이 CSV 값을 반영하지 못했다.");
            }
        }

        await StepAsync(nameof(VerifyDbWorkerReplayAndOwnershipAsync), () => VerifyDbWorkerReplayAndOwnershipAsync(developmentDirectory));
        await StepAsync(nameof(VerifyOperationReceiptRetentionAsync), () => VerifyOperationReceiptRetentionAsync(developmentDirectory));
        await StepAsync(nameof(VerifyCharacterCacheFailureAndRaceAsync), VerifyCharacterCacheFailureAndRaceAsync);
        Step(nameof(VerifyDbWorkerTimeout), VerifyDbWorkerTimeout);
    }
    finally
    {
        if (Directory.Exists(developmentDirectory))
        {
            Directory.Delete(developmentDirectory, true);
        }
    }

    if (passedSteps.Count != ExpectedSteps)
        throw new InvalidOperationException($"통과한 검사가 {passedSteps.Count}건이다(기대 {ExpectedSteps}건). 건너뛴 검사가 있거나 ExpectedSteps 를 고치지 않았다.");
    Console.WriteLine($"SharedPersistence SQLite probe passed. Steps={passedSteps.Count}");
}
finally
{
    if (File.Exists(databasePath))
    {
        File.Delete(databasePath);
    }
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
// 파티 가입은 읽은 뒤 쓰기 사이에 다른 Gateway가 끼어들 수 있다. 동시에 들어와도 한 명도 잃지 않아야 한다.
static async Task VerifyPartyConcurrentJoinAsync()
{
    using var redis = ConnectionMultiplexer.Connect(LocalRedis.Endpoint);
    var options = new GatewayOptions { GatewayBusKey = "test-gateway-bus" };
    var store = new GatewayServer.Redis.PartyStore(redis, options, NullLogger<GatewayServer.Redis.PartyStore>.Instance);
    var worldId = 90_000 + Random.Shared.Next(1000);
    var leader = 9_000_000_000L + Random.Shared.Next(1_000_000);
    for (var round = 0; round < 30; round++)
    {
        var party = store.Create(worldId, leader + round * 10, "leader");
        if (party is null) throw new InvalidOperationException("파티 생성 실패.");
        var joiners = Enumerable.Range(1, 3).Select(i => leader + round * 10 + i).ToArray();
        await Task.WhenAll(joiners.Select(id => Task.Run(() => store.Join(party.PartyId, worldId, id, $"member{id}"))));
        var stored = store.Read(party.PartyId);
        if (stored is null || stored.Members.Count != 4)
            throw new InvalidOperationException($"동시 가입 뒤 파티원이 {stored?.Members.Count}명이다(4명이어야 한다).");
        store.Disband(stored);
    }
    Console.WriteLine("Party concurrent join check passed.");
}

// Redis에 올라가는 값은 서명이 맞아야 받아들인다.
static void VerifyRedisValueSigning()
{
    var signer = new MessageSigner("key-a");
    var wrapped = signer.Wrap("{\"Kind\":1}");
    if (!signer.TryUnwrap(wrapped, out var payload) || payload != "{\"Kind\":1}") throw new InvalidOperationException("서명한 메시지를 풀지 못했다.");
    if (signer.TryUnwrap("{\"Kind\":1}", out _)) throw new InvalidOperationException("서명 없는 메시지를 받아들였다.");
    if (new MessageSigner("key-b").TryUnwrap(wrapped, out _)) throw new InvalidOperationException("다른 키로 서명한 메시지를 받아들였다.");
    if (signer.TryUnwrap(wrapped[..^1] + "x", out _)) throw new InvalidOperationException("변조한 메시지를 받아들였다.");
    Console.WriteLine("Redis value signing check passed.");
}

static void VerifyInstanceSlotLifecycle()
{
    using var redis = ConnectionMultiplexer.Connect(LocalRedis.Endpoint);
    var store = new GatewayServer.Redis.InstanceStore(redis, LoggerFactory.Create(builder => { }).CreateLogger<GatewayServer.Redis.InstanceStore>());
    // 실제 월드와 겹치지 않는 번호를 쓴다. 검사가 남의 자리를 지우면 안 된다.
    var worldId = 90_000 + Random.Shared.Next(1000);
    const int mapId = 90;
    int[] channels = [1, 2];
    var party = GatewayServer.Redis.InstanceStore.OwnerOf("party-a", 0);
    var solo = GatewayServer.Redis.InstanceStore.OwnerOf(string.Empty, 77);

    try
    {
        var first = store.Acquire(worldId, mapId, party, 11, channels);
        var second = store.Acquire(worldId, mapId, party, 12, channels);
        if (first != 1 || second != 1) throw new InvalidOperationException($"같은 주인이 다른 자리를 받았다. {first} != {second}");

        if (store.Release(worldId, mapId, first, party, 11)) throw new InvalidOperationException("아직 한 명이 남아 있는데 자리가 풀렸다.");
        if (redis.GetDatabase().StringGet($"instance-slot:{worldId}:{mapId}:{first}") != party)
            throw new InvalidOperationException("남은 사람이 있는데 자리 주인이 사라졌다.");

        if (!store.Release(worldId, mapId, first, party, 12)) throw new InvalidOperationException("마지막 한 명이 나갔는데 자리가 풀리지 않았다.");
        if (redis.GetDatabase().KeyExists($"instance-slot:{worldId}:{mapId}:{first}"))
            throw new InvalidOperationException("자리를 반납했는데 Redis 키가 남았다.");

        var reused = store.Acquire(worldId, mapId, solo, 77, channels);
        if (reused != first) throw new InvalidOperationException($"풀린 자리를 다음 주인이 받지 못했다. {reused}");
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

/// <summary>검증용 키 꾸러미. 부르는 쪽마다 서로 다른 키를 준다.</summary>
static InternalKeyRing TestKeyRing(params string[] callers)
    => InternalKeyRing.FromPairs(callers.Select(caller => new KeyValuePair<string, string>(caller, $"key-{caller}")));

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
static void VerifyServiceRegistryRedundancy()
{
    // 아무도 듣지 않는 포트. 등록소 한 대가 죽어 있는 상황을 이것으로 만든다.
    const string DeadEndpoint = "127.0.0.1:6399";
    var secondary = Environment.GetEnvironmentVariable("MMORPG_REDIS_SECONDARY");
    var worldId = 91_000 + Random.Shared.Next(1000);
    var registration = new SharedDiscovery.ServiceRegistration
    {
        Role = "field", ServiceId = $"registry-check-{worldId}", WorldId = worldId, ChannelId = 1,
        MapIds = [1], HttpBaseUrl = "http://127.0.0.1:1/", TcpHost = "127.0.0.1", TcpPort = 1,
    };
    var loggers = LoggerFactory.Create(builder => { });

    void RunWith(string endpoints, string description, bool expectFound)
    {
        using var connections = SharedDiscovery.ServiceRegistryConnections.Create(endpoints, null!, loggers.CreateLogger("discovery"));
        var registry = new SharedDiscovery.ServiceRegistry(connections, loggers.CreateLogger<SharedDiscovery.ServiceRegistry>());
        registry.Announce(registration);
        var found = registry.Lookup(worldId, "field").Any(entry => entry.ServiceId == registration.ServiceId);
        if (found != expectFound) throw new InvalidOperationException($"{description}: expected found={expectFound}, got {found}.");
        registry.Withdraw(registration);
        if (expectFound && registry.Lookup(worldId, "field").Any(entry => entry.ServiceId == registration.ServiceId))
            throw new InvalidOperationException($"{description}: withdraw did not remove the registration.");
    }

    RunWith($"{LocalRedis.Endpoint},{DeadEndpoint}", "live endpoint first", expectFound: true);
    RunWith($"{DeadEndpoint},{LocalRedis.Endpoint}", "dead endpoint first", expectFound: true);
    RunWith(DeadEndpoint, "every endpoint down", expectFound: false);

    if (string.IsNullOrWhiteSpace(secondary))
    {
        Console.WriteLine("Service registry redundancy check passed. Set MMORPG_REDIS_SECONDARY to also verify two live endpoints.");
        return;
    }

    // 두 대가 모두 살아 있으면 양쪽에 쓰여야 한다. 한쪽만 읽어도 찾아지는지 각각 확인한다.
    using (var both = SharedDiscovery.ServiceRegistryConnections.Create($"{LocalRedis.Endpoint},{secondary}", null!, loggers.CreateLogger("discovery")))
    {
        new SharedDiscovery.ServiceRegistry(both, loggers.CreateLogger<SharedDiscovery.ServiceRegistry>()).Announce(registration);
    }
    foreach (var endpoint in new[] { LocalRedis.Endpoint, secondary })
    {
        using var single = SharedDiscovery.ServiceRegistryConnections.Create(endpoint, null!, loggers.CreateLogger("discovery"));
        var registry = new SharedDiscovery.ServiceRegistry(single, loggers.CreateLogger<SharedDiscovery.ServiceRegistry>());
        if (!registry.Lookup(worldId, "field").Any(entry => entry.ServiceId == registration.ServiceId))
            throw new InvalidOperationException($"The registration did not reach {endpoint}.");
        registry.Withdraw(registration);
    }

    Console.WriteLine($"Service registry redundancy check passed. Two live endpoints verified: {LocalRedis.Endpoint}, {secondary}.");
}

static void VerifySharedProtocol()
{
    var request = new LoginRequest
    {
        AccountId = 101,
        EnterFieldToken = "token",
    };
    var data = MemoryPackSerializer.Serialize(request);
    PacketHeader.Write(data, PacketId.LoginRequest);

    if (PacketHeader.ReadId(data) != (ushort)PacketId.LoginRequest)
    {
        throw new InvalidOperationException("공개 패킷 ID 헤더 검증에 실패했다.");
    }

    var restoredRequest = MemoryPackSerializer.Deserialize<LoginRequest>(data);
    if (restoredRequest is null
        || restoredRequest.AccountId != request.AccountId
        || restoredRequest.EnterFieldToken != request.EnterFieldToken)
    {
        throw new InvalidOperationException("로그인 요청 직렬화 계약 검증에 실패했다.");
    }

    var fieldResponse = new FieldEnterResponse
    {
        Result = 0,
        CharacterId = 202,
        WorldId = 1,
        ChannelId = 2,
        MapId = 3,
        SpawnX = 12.5f,
        SpawnY = 24.5f,
    };
    var responseData = MemoryPackSerializer.Serialize(fieldResponse);
    PacketHeader.Write(responseData, PacketId.FieldEnterResponse);
    var restoredResponse = MemoryPackSerializer.Deserialize<FieldEnterResponse>(responseData);
    if (restoredResponse is null
        || restoredResponse.CharacterId != fieldResponse.CharacterId
        || restoredResponse.WorldId != fieldResponse.WorldId
        || restoredResponse.ChannelId != fieldResponse.ChannelId
        || restoredResponse.MapId != fieldResponse.MapId
        || restoredResponse.SpawnX != fieldResponse.SpawnX
        || restoredResponse.SpawnY != fieldResponse.SpawnY)
    {
        throw new InvalidOperationException("필드 입장 응답 직렬화 계약 검증에 실패했다.");
    }

    var equipmentRequest = new ChangeEquipmentRequest
    {
        CommandId = Guid.NewGuid().ToString("N"),
        Slot = (byte)EquipmentSlotCode.Weapon,
        CharacterItemId = 301,
        ExpectedVersion = 7,
    };
    var equipmentRequestData = MemoryPackSerializer.Serialize(equipmentRequest);
    PacketHeader.Write(equipmentRequestData, PacketId.ChangeEquipmentRequest);
    var restoredEquipmentRequest = MemoryPackSerializer.Deserialize<ChangeEquipmentRequest>(equipmentRequestData);
    if (PacketHeader.ReadId(equipmentRequestData) != (ushort)PacketId.ChangeEquipmentRequest
        || restoredEquipmentRequest?.CommandId != equipmentRequest.CommandId
        || restoredEquipmentRequest.Slot != equipmentRequest.Slot
        || restoredEquipmentRequest.CharacterItemId != equipmentRequest.CharacterItemId
        || restoredEquipmentRequest.ExpectedVersion != equipmentRequest.ExpectedVersion)
    {
        throw new InvalidOperationException("장비 변경 요청 직렬화 계약 검증에 실패했다.");
    }

    var appearanceChanged = new AppearanceChanged
    {
        CharacterId = 202,
        Appearance = new PlayerAppearance
        {
            BodyType = (byte)CharacterBodyType.Female,
            ClassCode = (byte)CharacterClassCode.Archer,
            Hat = 1,
            Top = 2,
            Bottom = 3,
            Shield = 1,
            Weapon = 3,
            Version = 7,
        },
    };
    var appearanceData = MemoryPackSerializer.Serialize(appearanceChanged);
    PacketHeader.Write(appearanceData, PacketId.AppearanceChanged);
    var restoredAppearance = MemoryPackSerializer.Deserialize<AppearanceChanged>(appearanceData);
    if (PacketHeader.ReadId(appearanceData) != (ushort)PacketId.AppearanceChanged
        || restoredAppearance?.CharacterId != appearanceChanged.CharacterId
        || restoredAppearance.Appearance.BodyType != appearanceChanged.Appearance.BodyType
        || restoredAppearance.Appearance.ClassCode != appearanceChanged.Appearance.ClassCode
        || restoredAppearance.Appearance.Weapon != appearanceChanged.Appearance.Weapon
        || restoredAppearance.Appearance.Version != appearanceChanged.Appearance.Version)
    {
        throw new InvalidOperationException("장비 외형 전파 직렬화 계약 검증에 실패했다.");
    }
}

static void VerifyAdmissionRegistry()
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
        throw new InvalidOperationException("Field admission idempotency verification failed.");
    var duplicate = new FieldJoinRequest
    {
        GatewayInstanceId = first.GatewayInstanceId, AdmissionId = Guid.NewGuid().ToString("N"),
        AccountId = 1, CharacterId = 11, NickName = "Second", WorldId = 1, ChannelId = 1,
    };
    if (registry.Join(duplicate).Result != (int)FieldAdmissionResult.AlreadyAdmitted)
        throw new InvalidOperationException("Field duplicate admission verification failed.");
    var renew = registry.Renew(first.GatewayInstanceId, [first.AdmissionId, duplicate.AdmissionId]);
    if (renew.RenewedAdmissionIds.Count != 1 || renew.MissingAdmissionIds.Count != 1)
        throw new InvalidOperationException("Field renewal verification failed.");
    registry.Leave(first.GatewayInstanceId, first.AdmissionId);
    registry.Leave(first.GatewayInstanceId, first.AdmissionId);
    if (registry.Count != 0) throw new InvalidOperationException("Field leave idempotency verification failed.");
}

static void VerifyFieldRuntimeContracts()
{
    var leave = MemoryPackSerializer.Serialize(new LeaveFieldRequest());
    PacketHeader.Write(leave, PacketId.LeaveFieldRequest);
    if (PacketHeader.ReadId(leave) != (ushort)PacketId.LeaveFieldRequest)
        throw new InvalidOperationException("정상 퇴장 패킷 계약 검증에 실패했다.");

    var ping = MemoryPackSerializer.Serialize(new LinkPing { Sequence = 9 });
    PacketHeader.Write(ping, PacketId.MoveInput);
    PacketHeader.WriteId(ping, (ushort)InternalFieldPacketId.LinkPing);
    var restoredPing = MemoryPackSerializer.Deserialize<LinkPing>(ping);
    if (PacketHeader.ReadId(ping) != (ushort)InternalFieldPacketId.LinkPing || restoredPing?.Sequence != 9)
        throw new InvalidOperationException("내부 링크 ping 계약 검증에 실패했다.");
}

// 시간에 걸린 규칙은 실제로 기다리지 않고 FakeTimeProvider로 시계를 밀어 경계 시점을 그대로 확인한다.
// 버프·쿨다운 만료 경계는 tests/UnitTests가 본다. 여기는 Field 입장 lease만 본다.
static void VerifyInjectedClock()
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
    if (registry.Join(join).Result != 0 || registry.Count != 1) throw new InvalidOperationException("lease 검증 준비에 실패했다.");
    time.Advance(TimeSpan.FromSeconds(options.LeaseSeconds - 1));
    if (registry.TakeExpired().Count != 0 || registry.Count != 1) throw new InvalidOperationException("lease가 만료 전에 회수됐다.");
    time.Advance(TimeSpan.FromSeconds(1));
    if (registry.TakeExpired().Count != 1 || registry.Count != 0) throw new InvalidOperationException("lease가 만료된 뒤에도 남아 있다.");
}

// 맵 자료가 서로 이어지는지 확인한다. 통행 판정 자체(IsWalkable)와 이동 적분은 tests/UnitTests가 본다.
static void VerifyMapRoutes()
{
    if (!MapCatalog.TryGetPortal(1, 2180, 1284, out var portal) || portal.TargetMapId != 2 || !MapCatalog.IsWalkable(portal.TargetMapId, portal.TargetX, portal.TargetY))
        throw new InvalidOperationException("Field portal route verification failed.");

    // 두 맵의 기본 Spawn과 포털 왕복이 모두 걸을 수 있는 칸인지 확인한다. 도착 칸이 다시 포털이면 무한 전이가 된다.
    foreach (var mapId in new[] { 1, 2 })
    {
        if (!MapCatalog.TryGet(mapId, out var map) || !MapCatalog.IsWalkable(mapId, map.SpawnX, map.SpawnY))
            throw new InvalidOperationException("Map spawn verification failed.");
        foreach (var route in map.Portals)
        {
            if (!MapCatalog.IsWalkable(mapId, route.X, route.Y)
                || !MapCatalog.IsWalkable(route.TargetMapId, route.TargetX, route.TargetY)
                || MapCatalog.TryGetPortal(route.TargetMapId, route.TargetX, route.TargetY, out _))
                throw new InvalidOperationException("Map portal round trip verification failed.");
        }
    }
}

// 한 FieldServer가 맵을 여러 개 담아도 시야에는 자기 맵의 플레이어만 들어와야 한다.
// AOI가 들어오면서 맵 필터는 별도 조건이 아니라 공간 격자의 성질이 됐다 — 섹터 키에 MapId가 들어 있다.
static void VerifyMapScopedSnapshot()
{
    var options = new FieldOptions
    {
        WorldId = 1, ChannelId = 1, MapId = 1, SpawnX = 1312, SpawnY = 896, MaxCharacters = 32,
        LeaseSeconds = 15, CleanupIntervalSeconds = 1, ServedMapIds = [1, 2], DbWorkerUrl = "http://127.0.0.1:11801/",
        DbWorkerInternalKey = "test-key", SaveIntervalSeconds = 5, GameTcpPort = 11601, Redis = LocalRedis.Endpoint
    };
    options.Validate();

    var world = NewWorld(new FakeTimeProvider());
    foreach (var mapId in options.ServedMapIds)
    {
        if (!MapCatalog.TryGet(mapId, out var map)) throw new InvalidOperationException("맵 자료 조회에 실패했다.");
        var admission = new FieldJoinRequest
        {
            GatewayInstanceId = Guid.NewGuid().ToString("N"), AdmissionId = Guid.NewGuid().ToString("N"), SessionId = $"map-{mapId}",
            AccountId = mapId, CharacterId = mapId, NickName = $"Map{mapId}", WorldId = 1, ChannelId = 1, MapId = mapId
        };
        if (!world.TryAdd(admission, new RuntimeData { MapId = mapId, PositionX = map.SpawnX, PositionY = map.SpawnY }))
            throw new InvalidOperationException("맵별 캐릭터 추가에 실패했다.");
    }

    var visiblePlayers = new HashSet<long>();
    var visibleNpcs = new HashSet<long>();
    foreach (var mapId in options.ServedMapIds)
    {
        if (!world.TryGetByCharacter(mapId, out var viewer)) throw new InvalidOperationException("맵별 캐릭터 조회에 실패했다.");
        world.CollectVisible(viewer, options.AoiRadius, visiblePlayers, visibleNpcs);
        if (visiblePlayers.Count != 1 || !visiblePlayers.Contains(mapId))
            throw new InvalidOperationException("시야 맵 필터 검증에 실패했다.");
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
static async Task VerifyOperationReceiptRetentionAsync(string dataDirectory)
{
    var options = new RelationalDatabaseOptions
    {
        Provider = "Sqlite",
        DataDirectory = dataDirectory,
        Connections = new Dictionary<string, string> { ["Game"] = "Data Source=game-world-1.db;Mode=ReadWrite;Foreign Keys=True;Pooling=False" },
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
        if (await ReceiptExistsAsync(connection, expired)) throw new InvalidOperationException("보관 기간이 지난 영수증이 남아 있다.");
        if (!await ReceiptExistsAsync(connection, recent)) throw new InvalidOperationException("보관 기간 안의 영수증이 지워졌다.");
    }

    Console.WriteLine("Operation receipt retention check passed.");
}

static async Task InsertReceiptAsync(System.Data.Common.DbConnection connection, string requestId, long completedAtUnixMs)
{
    await using var command = connection.CreateCommand();
    command.CommandText = "INSERT INTO OperationReceipt (RequestId,Operation,PayloadHash,ResponseJson,CompletedAtUnixMs) VALUES ($id,'check',$hash,'{}',$time)";
    command.Parameters.Add(new Microsoft.Data.Sqlite.SqliteParameter("$id", requestId));
    command.Parameters.Add(new Microsoft.Data.Sqlite.SqliteParameter("$hash", new string('0', 64)));
    command.Parameters.Add(new Microsoft.Data.Sqlite.SqliteParameter("$time", completedAtUnixMs));
    await command.ExecuteNonQueryAsync();
}

static async Task<bool> ReceiptExistsAsync(System.Data.Common.DbConnection connection, string requestId)
{
    await using var command = connection.CreateCommand();
    command.CommandText = "SELECT COUNT(*) FROM OperationReceipt WHERE RequestId = $id";
    command.Parameters.Add(new Microsoft.Data.Sqlite.SqliteParameter("$id", requestId));
    return Convert.ToInt64(await command.ExecuteScalarAsync()) > 0;
}

static async Task VerifyDbWorkerReplayAndOwnershipAsync(string dataDirectory)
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
    var characters = new CharacterRepository(connections, new SqliteDatabaseDialect(), new DbWorkerOptions { WorldId = 1, WriterLeaseSeconds = 5 });
    var defaults = await characters.DefaultsAsync(CancellationToken.None);
    if (defaults.Result != 0 || defaults.Data is null) throw new InvalidOperationException("Character defaults verification failed.");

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
        throw new InvalidOperationException("Character create replay verification failed.");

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
        throw new InvalidOperationException("Character request conflict verification failed.");

    var firstOwner = "field:first";
    var acquired = await characters.AcquireAsync(new RuntimeAcquireRequest { WorldId = 1, CharacterId = created.Data, OwnerId = firstOwner, RequestId = Guid.NewGuid().ToString("N") }, CancellationToken.None);
    if (acquired.Result != 0 || acquired.Data is null) throw new InvalidOperationException("Runtime acquire verification failed.");

    var save = new RuntimeSaveRequest
    {
        WorldId = 1,
        CharacterId = created.Data,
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
    if (saved.Result != 0 || saved.Data is null || replayedSave.Result != 0 || replayedSave.Data is null || replayedSave.Data.StateVersion != saved.Data.StateVersion)
        throw new InvalidOperationException("Runtime save replay verification failed.");

    if ((await characters.SaveAsync(new RuntimeSaveRequest
    {
        WorldId = save.WorldId, CharacterId = save.CharacterId, OwnerId = save.OwnerId, OwnerEpoch = save.OwnerEpoch,
        ExpectedVersion = save.ExpectedVersion, MapId = save.MapId, PositionX = save.PositionX + 1, PositionY = save.PositionY, RequestId = save.RequestId
    }, CancellationToken.None)).Result != (int)CharacterServiceResult.RequestConflict)
        throw new InvalidOperationException("Runtime save request conflict verification failed.");

    await using (var connection = await connections.OpenAsync("Game"))
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "UPDATE CharacterRuntime SET LeaseExpiresAtUnixMs=0 WHERE CharacterId=@id";
        var id = command.CreateParameter();
        id.ParameterName = "@id";
        id.Value = created.Data;
        command.Parameters.Add(id);
        await command.ExecuteNonQueryAsync();
    }

    var secondOwner = "field:second";
    var replacement = await characters.AcquireAsync(new RuntimeAcquireRequest { WorldId = 1, CharacterId = created.Data, OwnerId = secondOwner, RequestId = Guid.NewGuid().ToString("N") }, CancellationToken.None);
    if (replacement.Result != 0 || replacement.Data is null || replacement.Data.OwnerEpoch <= acquired.Data.OwnerEpoch)
        throw new InvalidOperationException("Writer replacement verification failed.");
    var staleSave = new RuntimeSaveRequest
    {
        WorldId = save.WorldId, CharacterId = save.CharacterId, OwnerId = save.OwnerId, OwnerEpoch = save.OwnerEpoch,
        ExpectedVersion = save.ExpectedVersion, MapId = save.MapId, PositionX = save.PositionX, PositionY = save.PositionY,
        RequestId = Guid.NewGuid().ToString("N")
    };
    if ((await characters.SaveAsync(staleSave, CancellationToken.None)).Result != (int)CharacterServiceResult.VersionConflict)
        throw new InvalidOperationException("Stale writer save verification failed.");

    var npcs = new NpcRepository(connections, new SqliteDatabaseDialect(), new DbWorkerOptions { WorldId = 1, WriterLeaseSeconds = 5 });
    // NPC 소유권은 맵 단위다. 같은 맵은 하나만 잡을 수 있고, 다른 맵은 동시에 잡힌다 —
    // 이 두 가지가 함께 성립해야 NPCServer 여러 대가 맵을 나눠 맡을 수 있다.
    var npcFirst = await npcs.AcquireAsync(new NpcLeaseRequest { WorldId = 1, MapId = 1, OwnerId = "npc:first", RequestId = Guid.NewGuid().ToString("N") }, CancellationToken.None);
    var npcSecond = await npcs.AcquireAsync(new NpcLeaseRequest { WorldId = 1, MapId = 1, OwnerId = "npc:second", RequestId = Guid.NewGuid().ToString("N") }, CancellationToken.None);
    var npcOtherMap = await npcs.AcquireAsync(new NpcLeaseRequest { WorldId = 1, MapId = 2, OwnerId = "npc:second", RequestId = Guid.NewGuid().ToString("N") }, CancellationToken.None);
    if (npcFirst.Result != 0 || npcFirst.Data is null || npcSecond.Result != (int)CharacterServiceResult.Busy || npcOtherMap.Result != 0)
        throw new InvalidOperationException("NPC per-map owner verification failed.");
    var npcSaved = await npcs.SaveAsync(new NpcSaveRequest
    {
        WorldId = 1,
        MapId = 1,
        OwnerId = "npc:first",
        OwnerEpoch = npcFirst.Data.OwnerEpoch,
        RequestId = Guid.NewGuid().ToString("N"),
        Npcs = [new NpcStateData { NpcId = 101, PositionX = 336, PositionY = 640, PatrolTarget = 1, ExpectedVersion = 0 }]
    }, CancellationToken.None);
    var npcLoaded = await npcs.LoadAsync(new NpcLeaseRequest { WorldId = 1, MapId = 1, OwnerId = "npc:first", OwnerEpoch = npcFirst.Data.OwnerEpoch, RequestId = Guid.NewGuid().ToString("N") }, CancellationToken.None);
    if (npcSaved.Result != 0 || npcLoaded.Result != 0 || npcLoaded.Data?.Npcs.Single(npc => npc.NpcId == 101).PositionX != 336
        || npcLoaded.Data.Npcs.Any(npc => npc.MapId != 1))
        throw new InvalidOperationException("NPC state restore verification failed.");

    // 활성 맵의 NPC는 Field가 스폰 자료로 직접 만들어 소유한다. 배치 조회에 lease는 필요 없다.
    var spawns = await npcs.SpawnsAsync(new NpcSpawnCatalogRequest { WorldId = 1, MapIds = [1] }, CancellationToken.None);
    if (spawns.Result != 0 || spawns.Data is null || spawns.Data.Npcs.Count == 0 || spawns.Data.Npcs.Any(npc => npc.MapId != 1 || npc.NpcTypeId <= 0))
        throw new InvalidOperationException("NPC spawn catalog verification failed.");

    var combatOptions = new DbWorkerOptions { WorldId = 1, InventoryCapacity = 64, Redis = LocalRedis.Endpoint };
    var combat = new CombatRepository(connections, new SqliteDatabaseDialect(), combatOptions,
        new QuestRepository(connections, new SqliteDatabaseDialect(), combatOptions));
    var catalog = await combat.CatalogAsync(CancellationToken.None);
    if (catalog.Result != 0 || catalog.Data is null || catalog.Data.ClassStats.Count == 0 || catalog.Data.NpcTypes.Count == 0 || catalog.Data.LevelExps.Count == 0)
        throw new InvalidOperationException("Combat catalog verification failed.");

    // 같은 처치(같은 RequestId)를 두 번 보내도 경험치·골드가 한 번만 들어가야 한다.
    var killRequestId = FieldRuntime.KillRequestId(1, 101, 1);
    var reward = new CombatRewardRequest
    {
        WorldId = 1, RequestId = killRequestId, CharacterId = created.Data, OwnerId = secondOwner,
        OwnerEpoch = replacement.Data.OwnerEpoch, ClassCode = 0, Exp = 25, Gold = 3, ItemCodes = [3001],
    };
    var firstReward = await combat.RewardAsync(reward, CancellationToken.None);
    var replayedReward = await combat.RewardAsync(reward, CancellationToken.None);
    if (firstReward.Result != 0 || firstReward.Data is null || firstReward.Data.Exp != 25 || firstReward.Data.Gold != 3
        || replayedReward.Result != 0 || replayedReward.Data is null || replayedReward.Data.Exp != firstReward.Data.Exp || replayedReward.Data.Gold != firstReward.Data.Gold)
        throw new InvalidOperationException("Kill reward idempotency verification failed.");
    if (killRequestId != FieldRuntime.KillRequestId(1, 101, 1) || killRequestId == FieldRuntime.KillRequestId(1, 101, 2) || !Guid.TryParseExact(killRequestId, "N", out _))
        throw new InvalidOperationException("Kill request id verification failed.");

    // 레벨업: 이 직업의 1레벨 필요 경험치를 한 번에 넘기면 레벨이 오르고 새 스킬을 배운다.
    var levelUp = await combat.RewardAsync(new CombatRewardRequest
    {
        WorldId = 1, RequestId = FieldRuntime.KillRequestId(1, 102, 1), CharacterId = created.Data, OwnerId = secondOwner,
        OwnerEpoch = replacement.Data.OwnerEpoch, ClassCode = 0, Exp = (int)catalog.Data.LevelExps.Single(level => level.Level == 1).NeedExp, Gold = 0,
    }, CancellationToken.None);
    if (levelUp.Result != 0 || levelUp.Data is null || !levelUp.Data.LeveledUp || levelUp.Data.Level != 2)
        throw new InvalidOperationException("Level up verification failed.");

    var fieldClock = new FakeTimeProvider();
    var owned = NewWorld(fieldClock, catalog.Data);
    owned.LoadNpcs(spawns.Data.Npcs);
    if (owned.NpcCount == 0 || owned.LiveNpcsOn(1).Count() != owned.NpcCount)
        throw new InvalidOperationException("Field NPC ownership verification failed.");
    var target = owned.LiveNpcsOn(1).First();
    if (target.TakeDamage(target.Type.MaxHp, fieldClock.GetTimestamp()) != target.Type.MaxHp || target.Alive || target.DeathSequence != 1)
        throw new InvalidOperationException("Field NPC death verification failed.");
    if (owned.LiveNpcsOn(1).Any(npc => npc.NpcId == target.NpcId))
        throw new InvalidOperationException("Dead NPC must disappear from the vision set.");
    fieldClock.Advance(TimeSpan.FromMilliseconds(target.Type.RespawnMs));
    target.Tick(fieldClock.GetTimestamp());
    if (!target.Alive || target.Hp != target.Type.MaxHp)
        throw new InvalidOperationException("Field NPC respawn verification failed.");
}

// FieldWorld는 능력치·NPC 종류 표를 함께 받는다. 표를 주지 않으면 내장 기본값으로 동작한다.
static FieldWorld NewWorld(TimeProvider time, CombatCatalogData? catalog = null)
{
    var stats = new StatCatalog();
    var npcTypes = new NpcTypeCatalog();
    if (catalog is not null)
    {
        stats.Load(catalog.ClassStats, catalog.LevelExps);
        npcTypes.Load(catalog.NpcTypes, catalog.Drops);
    }
    return new FieldWorld(stats, npcTypes, time);
}

static async Task VerifyCharacterCacheFailureAndRaceAsync()
{
    var options = new CharacterInfoOptions
    {
        AcceptedKeys = TestKeyRing("login"),
        CacheSeconds = 3,
        Worlds = [new CharacterInfoWorldOptions { WorldId = 1, DbWorkerBaseUrl = "http://worker.test/", InternalKey = "test-key" }]
    };

    using (var unavailableRedis = ConnectionMultiplexer.Connect(new ConfigurationOptions
    {
        AbortOnConnectFail = false,
        ConnectTimeout = 100,
        SyncTimeout = 100,
        EndPoints = { "127.0.0.1:1" }
    }))
    {
        var service = new CharacterInfoService(new DbWorkerClient(new TestHttpClientFactory(new CharacterInfoHandler()), options), options, unavailableRedis);
        var fallback = await service.ListAsync(new CharacterListRequest { WorldId = 1, AccountId = 7010 }, CancellationToken.None);
        if (fallback.Result != 0) throw new InvalidOperationException("Character Redis failure fallback verification failed.");
    }

    using var redis = ConnectionMultiplexer.Connect($"{LocalRedis.Endpoint},abortConnect=false,connectTimeout=1000");
    var handler = new CharacterInfoHandler(deferList: true);
    var raceService = new CharacterInfoService(new DbWorkerClient(new TestHttpClientFactory(handler), options), options, redis);
    const long accountId = 7011;
    var cacheKey = $"characters:1:{accountId}:list";
    await redis.GetDatabase().KeyDeleteAsync(cacheKey);
    var list = raceService.ListAsync(new CharacterListRequest { WorldId = 1, AccountId = accountId }, CancellationToken.None);
    await handler.ListRequested.Task.WaitAsync(TimeSpan.FromSeconds(3));
    var deleted = await raceService.DeleteAsync(new CharacterDeleteRequest { WorldId = 1, AccountId = accountId, CharacterId = 1, NickName = "Race", RequestId = Guid.NewGuid().ToString("N") }, CancellationToken.None);
    if (deleted.Result != 0) throw new InvalidOperationException($"Character delete race setup failed. Result={deleted.Result}.");
    handler.ReleaseList();
    if ((await list).Result != 0 || (await redis.GetDatabase().StringGetAsync(cacheKey)).HasValue)
        throw new InvalidOperationException("Character cache generation race verification failed.");
}

static void VerifyDbWorkerTimeout()
{
    using var client = new HttpClient(new NeverCompletingHttpHandler()) { BaseAddress = new Uri("http://worker.test/"), Timeout = TimeSpan.FromMilliseconds(100) };
    var worker = new FieldServer.Infrastructure.DbWorkerClient(client, new FieldOptions { DbWorkerInternalKey = "test-key" });
    var result = worker.Acquire(new FieldJoinRequest { WorldId = 1, CharacterId = 1 }, "field:timeout", CancellationToken.None);
    if (result.Result != (int)CharacterServiceResult.DatabaseFailure)
        throw new InvalidOperationException("DBWorker timeout failure verification failed.");
}

static void VerifyServerConfigurationContracts()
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
        throw new InvalidOperationException("Server instance identifier verification failed.");

    var wrongRoleRejected = false;
    try { identity.Validate("gateway", true); }
    catch (InvalidOperationException) { wrongRoleRejected = true; }
    if (!wrongRoleRejected)
        throw new InvalidOperationException("Service role mismatch was not rejected.");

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

    // Field 주소는 더 이상 설정에 없다. 표는 등록소가 준 목록으로 갈아 끼운다.
    // 같은 맵이 채널만 다르게 여러 번 나오는 것은 정상이고, 같은 (맵, 채널)을 둘이 주장하면 둘 다 버린다.
    var routeTable = new FieldRouteTable();
    var changed = routeTable.Update(
    [
        new FieldRouteOptions { MapId = 1, ChannelId = 1, FieldInstanceName = "field-map-1-ch1", HttpBaseUrl = "http://127.0.0.1:11600/", TcpHost = "127.0.0.1", TcpPort = 11601 },
        new FieldRouteOptions { MapId = 1, ChannelId = 2, FieldInstanceName = "field-map-1-ch2", HttpBaseUrl = "http://127.0.0.1:11602/", TcpHost = "127.0.0.1", TcpPort = 11603 },
        new FieldRouteOptions { MapId = 2, ChannelId = 1, FieldInstanceName = "field-map-2-ch1", HttpBaseUrl = "http://127.0.0.1:11604/", TcpHost = "127.0.0.1", TcpPort = 11605 },
        new FieldRouteOptions { MapId = 2, ChannelId = 1, FieldInstanceName = "field-map-2-imposter", HttpBaseUrl = "http://127.0.0.1:11606/", TcpHost = "127.0.0.1", TcpPort = 11607 },
    ]);
    if (!changed || routeTable.Routes.Count != 2 || !routeTable.TryGet(1, 1, out _) || !routeTable.TryGet(1, 2, out _)
        || routeTable.TryGet(2, 1, out _) || !routeTable.ChannelsOf(1).SequenceEqual([1, 2]))
        throw new InvalidOperationException("Field route discovery verification failed.");
    if (routeTable.Update([.. routeTable.Routes]))
        throw new InvalidOperationException("Field route table reported a change when nothing changed.");

    var field = new FieldOptions
    {
        WorldId = 1, ChannelId = 1, MapId = 1, SpawnX = 1312, SpawnY = 896, MaxCharacters = 32,
        LeaseSeconds = 15, CleanupIntervalSeconds = 1, ServedMapIds = [1], DbWorkerUrl = "http://127.0.0.1:11801/",
        DbWorkerInternalKey = "test-key", SaveIntervalSeconds = 5, GameTcpPort = 11601, Redis = LocalRedis.Endpoint
    };
    field.Validate();

    new DbWorkerOptions { WorldId = 1, AcceptedKeys = TestKeyRing("gateway", "field", "npc", "character-info", "ops"), WriterLeaseSeconds = 20, Redis = LocalRedis.Endpoint }.Validate();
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

static async Task VerifyBoundedQueuesAndTransferCancellationAsync()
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
    // DB 스레드는 결과를 로직 큐에 넣는다. 여기서는 로직 스레드 대신 검사가 큐를 직접 비운다.
    var logic = new FieldServer.Infrastructure.LogicQueue();
    void DrainLogic() { while (logic.TryTake(out var work)) work(); }
    var processor = new FieldServer.Infrastructure.DbOperationProcessor(new FieldServer.Infrastructure.DbWorkerClient(http, options), logic, options, NullLogger<FieldServer.Infrastructure.DbOperationProcessor>.Instance);
    var overflow = new Dictionary<string, int>();
    for (var index = 0; index < 64; index++)
        processor.Acquire(new FieldJoinRequest { WorldId = 1, CharacterId = index + 1 }, $"queue:{index}", _ => { });
    processor.Acquire(new FieldJoinRequest { WorldId = 1, CharacterId = 999 }, "queue:overflow", response => overflow["admission"] = response.Result);
    for (var index = 0; index < 256; index++)
        processor.Save(new PlayerSave(1, index + 1, $"save:{index}", 1, 1, 1, 1312, 896, 100, 0, Guid.NewGuid().ToString("N")), FieldServer.Infrastructure.DbLane.Save, _ => { });
    processor.Save(new PlayerSave(1, 999, "save:overflow", 1, 1, 1, 1312, 896, 100, 0, Guid.NewGuid().ToString("N")), FieldServer.Infrastructure.DbLane.Save, response => overflow["save"] = response.Result);
    for (var index = 0; index < 128; index++)
        processor.LoadEquipment(1, index + 1, _ => { });
    processor.LoadEquipment(1, 999, response => overflow["content"] = response.Result);
    // 가득 찬 줄은 맡기지 않고 그 자리에서 "결과 모름"을 큐에 넣는다. DB 스레드를 시작하기 전이라 다른 결과는 아직 없다.
    DrainLogic();
    foreach (var lane in new[] { "admission", "save", "content" })
    {
        if (overflow.GetValueOrDefault(lane) != (int)CharacterServiceResult.Overloaded)
            throw new InvalidOperationException($"Field {lane} lane overflow was not rejected immediately.");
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
        throw new InvalidOperationException("Field admission did not pass while the save lane was full.");
    // 멈추면 붙잡혀 있던 저장·콘텐츠 요청이 취소되고 DB 스레드가 끝난다.
    await processor.StopAsync(CancellationToken.None);

    // 큐 항목 수명은 실전 기본값(5초) 그대로 두고, 기다리는 대신 시계를 민다.
    var time = new FakeTimeProvider();
    var registry = new AdmissionRegistry(options, time);
    var world = NewWorld(time);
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
    var runtimeLogic = new FieldServer.Infrastructure.LogicQueue();
    var runtimeProcessor = new FieldServer.Infrastructure.DbOperationProcessor(new FieldServer.Infrastructure.DbWorkerClient(http, options), runtimeLogic, options, NullLogger<FieldServer.Infrastructure.DbOperationProcessor>.Instance);
    var runtime = new FieldRuntime(registry, world, new AoiPublisher(world, options), new SkillCatalog(), new StatCatalog(), new NpcTypeCatalog(), runtimeProcessor, runtimeLogic, options, time, Microsoft.Extensions.Logging.Abstractions.NullLogger<FieldRuntime>.Instance);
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

        // 주인 Gateway는 자기 패킷을 가져가고, 남의 Gateway 소유 항목은 수명이 지나면 버려져 큐가 0으로 수렴해야 한다.
        // 게임 루프가 매 주기 시야 패킷도 함께 만들어 두므로, 여기서는 응답 패킷만 골라 센다.
        var inventoryRequest = MemoryPackSerializer.Serialize(new EquipmentInventoryRequest());
        PacketHeader.Write(inventoryRequest, PacketId.EquipmentInventoryRequest);
        runtime.QueueClientPacket(admission.GatewayInstanceId, admission.SessionId, admission.AdmissionId, admission.RouteEpoch, inventoryRequest);
        if (CountResponses(await runtime.TakeOutboundAsync(admission.GatewayInstanceId, CancellationToken.None)) != 1)
            throw new InvalidOperationException("주인 Gateway가 자기 패킷을 가져가지 못했다.");

        var departedGateway = Guid.NewGuid().ToString("N");
        runtime.QueueClientPacket(admission.GatewayInstanceId, admission.SessionId, admission.AdmissionId, admission.RouteEpoch, inventoryRequest);
        if (CountResponses(await runtime.TakeOutboundAsync(departedGateway, CancellationToken.None)) != 0)
            throw new InvalidOperationException("다른 Gateway가 남의 패킷을 가져갔다.");
        var droppedBefore = runtime.DroppedQueueItems;
        time.Advance(TimeSpan.FromMilliseconds(options.DeferredItemLifetimeMs + 1));
        await runtime.TakeOutboundAsync(departedGateway, CancellationToken.None);
        if (runtime.DroppedQueueItems <= droppedBefore
            || CountResponses(await runtime.TakeOutboundAsync(admission.GatewayInstanceId, CancellationToken.None)) != 0)
            throw new InvalidOperationException("수명이 지난 큐 항목이 버려지지 않았다.");
    }
    finally
    {
        await runtime.StopAsync(CancellationToken.None);
    }
}

// 시야 패킷은 게임 루프가 주기마다 만들어 넣는다. 큐 소유권 검증에서 세고 싶은 것은 요청에 대한 응답뿐이다.
static int CountResponses(FieldOutbound outbound) => outbound.Packets.Count(packet =>
    (PacketId)PacketHeader.ReadId(packet.Buffer.AsSpan(0, packet.Length)) is not (PacketId.EntityEnter or PacketId.EntityDelta or PacketId.EntityLeave));

static async Task RunDatabaseSetupAsync(string dataDirectory)
{
    var root = Environment.CurrentDirectory;
    var toolPath = Path.Combine(root, "tools", "DatabaseSetup", "bin", "Debug", "DatabaseSetup.dll");
    var startInfo = new ProcessStartInfo("dotnet") { WorkingDirectory = root, RedirectStandardError = true };
    startInfo.ArgumentList.Add(toolPath);
    startInfo.ArgumentList.Add("--provider");
    startInfo.ArgumentList.Add("Sqlite");
    startInfo.ArgumentList.Add("--initialize-development");
    startInfo.ArgumentList.Add("--data-directory");
    startInfo.ArgumentList.Add(dataDirectory);

    using var process = Process.Start(startInfo) ?? throw new InvalidOperationException("DatabaseSetup을 시작하지 못했다.");
    var standardError = await process.StandardError.ReadToEndAsync();
    await process.WaitForExitAsync();
    if (process.ExitCode != 0)
    {
        throw new InvalidOperationException($"DatabaseSetup 실행에 실패했다: {standardError}");
    }
}

// migration이 나중에 더하는 것들이다. 현재 스키마에서 이것들을 빼야 "version 1 시절의 DB"가 되고,
// 그래야 migration이 실제로 열과 표를 더하는지 확인할 수 있다. 같은 이름의 열이 다른 표에도 있으므로
// (Character.Hp는 처음부터 있었고 CharacterRuntime.Hp는 008이 더했다) 반드시 표와 짝으로 적는다.
// 예전 DB를 흉내 낸다: 마이그레이션 사다리의 첫 칸(0001_baseline)까지만 올린 game DB다.
// 예전에는 현재 전체 스키마에서 "나중에 추가된 열·표"를 문자열로 골라내 되돌려 만들었는데,
// 그 목록을 손으로 관리해야 했고 실제 마이그레이션과 어긋나도 아무도 몰랐다.
static async Task CreateLegacyGameDatabaseAsync(string dataDirectory)
{
    Directory.CreateDirectory(dataDirectory);
    await File.WriteAllBytesAsync(Path.Combine(dataDirectory, "game-world-1.db"), []);
    var options = new RelationalDatabaseOptions
    {
        Provider = "Sqlite",
        DataDirectory = dataDirectory,
        Connections = new Dictionary<string, string>
        {
            ["Legacy"] = "Data Source=game-world-1.db;Mode=ReadWrite;Foreign Keys=True;Pooling=False"
        }
    };
    var factory = new RelationalConnectionFactory(Options.Create(options));
    var runner = new MigrationRunner(factory, new SqliteDatabaseDialect(), RepositoryPaths.FindRoot());
    await runner.UpAsync("Legacy", "game", targetOrder: 1);

    await using var connection = await factory.OpenAsync("Legacy");
    await using var command = connection.CreateCommand();
    command.CommandText = "INSERT INTO Character (AccountId, Nickname, Exp, Level, Hp, Mp, LocationX, LocationY, Gold) VALUES (98, 'Legacy', 0, 1, 100, 50, 128, 128, 0);";
    await command.ExecuteNonQueryAsync();
}

static string GetArgument(string[] arguments, string name, string fallback)
{
    var index = Array.IndexOf(arguments, name);
    return index >= 0 && index < arguments.Length - 1 ? arguments[index + 1] : fallback;
}

sealed class TestHttpClientFactory(HttpMessageHandler handler) : IHttpClientFactory
{
    public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
}

sealed class CharacterInfoHandler(bool deferList = false) : HttpMessageHandler
{
    private readonly TaskCompletionSource _listRelease = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public TaskCompletionSource ListRequested { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public void ReleaseList() => _listRelease.TrySetResult();

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (request.RequestUri?.ToString().EndsWith("/list", StringComparison.Ordinal) == true)
        {
            ListRequested.TrySetResult();
            if (deferList) await _listRelease.Task.WaitAsync(cancellationToken);
            return Json(new CharacterServiceResponse<CharacterListData> { Result = 0, Data = new CharacterListData() });
        }

        if (request.RequestUri?.ToString().EndsWith("/delete", StringComparison.Ordinal) == true)
            return Json(new CharacterServiceResponse<object> { Result = 0, Data = new object() });

        return new HttpResponseMessage(HttpStatusCode.NotFound);
    }

    private static HttpResponseMessage Json<T>(T value) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(JsonSerializer.Serialize(value), Encoding.UTF8, "application/json")
    };
}

sealed class DelayedHttpHandler : HttpMessageHandler
{
    // Field·NPC의 DB 스레드는 동기 Send를 쓴다.
    protected override HttpResponseMessage Send(HttpRequestMessage request, CancellationToken cancellationToken)
        => SendAsync(request, cancellationToken).GetAwaiter().GetResult();

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (request.RequestUri?.AbsolutePath.EndsWith("/acquire", StringComparison.OrdinalIgnoreCase) == true)
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = JsonContent.Create(new CharacterServiceResponse<RuntimeData>()) });
        return Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken).ContinueWith<HttpResponseMessage>(_ => throw new OperationCanceledException(), CancellationToken.None);
    }
}

sealed class NeverCompletingHttpHandler : HttpMessageHandler
{
    protected override HttpResponseMessage Send(HttpRequestMessage request, CancellationToken cancellationToken)
        => SendAsync(request, cancellationToken).GetAwaiter().GetResult();

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
        throw new InvalidOperationException("Unreachable after cancellation.");
    }
}
