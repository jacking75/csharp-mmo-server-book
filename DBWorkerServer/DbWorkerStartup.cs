using Serilog;
using SharedDiscovery;
using SharedObservability;
using SharedPersistence;
using SharedProtocol;
using StackExchange.Redis;

namespace DBWorkerServer;

/// <summary>DBWorker 기동 단계: 서비스 등록과 DB 격리 수준 확인.</summary>
internal static class DbWorkerStartup
{
    public static void AddDbWorkerServices(this WebApplicationBuilder builder, DbWorkerOptions options, ServerIdentityOptions identity)
    {
        AddObservability(builder, identity);
        AddCoreServices(builder, options, identity);
        AddRedisAndDiscovery(builder, options, identity);
        AddBackgroundServices(builder);
    }

    private static void AddObservability(WebApplicationBuilder builder, ServerIdentityOptions identity)
    {
        builder.AddGameServerLogging(identity.ServiceId);

        // /metrics는 서비스 포트(Urls)에 함께 연다. 프로세스마다 이미 고유한 포트라 충돌이 없다.
        builder.AddGameServerMetrics(identity.ServiceId, DbWorkerMetrics.MeterName);

        // DB 구간 span은 드라이버가 이미 만든다. 리포지토리마다 계측을 흩뿌리지 않고 그 원본만 켠다.
        // 로컬에서 쓰는 Sqlite 드라이버에는 계측이 없어 이 구간이 비는데, 그때는 DBWorker의 서버 span이 마지막 단계다.
        // 주기 경로인 NPC 소유권 확인(/internal/npcs/owner)은 Field가 스냅샷마다 부르므로 제외한다.
        builder.AddGameServerTracing(identity.ServiceId, ["MySqlConnector", "Npgsql"], "/internal/npcs/owner");

        // 게임 루프가 없는 서버라 liveness는 "프로세스가 응답하는가"가 전부다. readiness만 DB 접속을 본다.
        builder.Services.AddServiceDrain();
        builder.Services.AddHealthChecks()
            // 종료가 시작되면 readiness가 먼저 내려간다. Field·NPC는 이 신호로 다른 DBWorker를 찾는다.
            .AddDrainCheck()
            // 접속만이 아니라 핵심 표가 있는지까지 본다. 마이그레이션 전의 빈 DB는 ready가 아니다.
            .AddServiceCheck<SchemaProbe>("database", async (schema, token) =>
                await schema.TablesExistAsync("Game", ["Character", "CharacterRuntime", "OperationReceipt"], token)
                && await schema.TablesExistAsync("Master", ["CharacterInfo", "Skill", "ClassStat", "NpcType"], token),
                GameServerHealthChecks.ReadyTag);
    }

    private static void AddCoreServices(WebApplicationBuilder builder, DbWorkerOptions options, ServerIdentityOptions identity)
    {
        builder.Services.AddSingleton<DbWorkerMetrics>();
        builder.Services.AddSingleton(options);
        builder.Services.AddSingleton(identity);
        builder.Services.AddSingleton(new ServerInstance(identity));

        // 동시 DB 요청 수는 커넥션 풀 상한(RelationalDatabase:MaxPoolSize)을 따른다. 제한기를 통과한 요청이 풀에서 또 줄 서지 않게 하고,
        // 값을 하나만 고치면 둘이 함께 바뀐다. SQLite는 쓰기가 파일 하나에 직렬화되어 동시성을 올려도 줄만 길어지므로 8로 둔다.
        var database = builder.Configuration.GetSection(RelationalDatabaseOptions.SectionName).Get<RelationalDatabaseOptions>()
            ?? new RelationalDatabaseOptions();
        builder.Services.AddSingleton(new DbRequestLimiter(database.Provider.Equals("Sqlite", StringComparison.OrdinalIgnoreCase) ? 8
            : database.MaxPoolSize > 0 ? database.MaxPoolSize : RelationalDatabaseOptions.ProviderDefaultPoolSize));

        builder.Services.AddScoped<CharacterRepository>();
        builder.Services.AddScoped<NpcRepository>();
        builder.Services.AddScoped<SkillRepository>();
        builder.Services.AddScoped<CombatRepository>();
        builder.Services.AddScoped<ItemRepository>();
        builder.Services.AddScoped<GmRepository>();
        builder.Services.AddScoped<SocialRepository>();
        builder.Services.AddScoped<EconomyRepository>();
        builder.Services.AddScoped<QuestRepository>();
    }

    private static void AddRedisAndDiscovery(WebApplicationBuilder builder, DbWorkerOptions options, ServerIdentityOptions identity)
    {
        // 랭킹은 Redis Sorted Set 이 주인이다. 주기 스냅샷은 배경 서비스가 뜬다.
        var redis = ConnectionMultiplexer.Connect(options.Redis);
        builder.Services.AddSingleton<IConnectionMultiplexer>(redis);

        // 등록소. 이 월드의 DBWorker 주소를 Field·Gateway·NPC·CharacterInfo 가 여기서 찾는다.
        // 등록소는 게임 Redis 와 나눌 수 있고, 여러 대에 이중으로 쓸 수도 있다.
        using (var startupLoggers = LoggerFactory.Create(logging => logging.AddSerilog()))
        {
            builder.Services.AddSingleton(ServiceRegistryConnections.Create(
                builder.Configuration[ServiceRegistryConnections.ConfigurationKey], redis, startupLoggers.CreateLogger("discovery")));
        }

        builder.Services.AddServiceDiscovery(new ServiceRegistration
        {
            Role = "db-worker",
            ServiceId = identity.ServiceId,
            WorldId = options.WorldId,
            HttpBaseUrl = ServiceAddress.Of(builder.Configuration["Urls"], options.AdvertiseHost),
        });
    }

    private static void AddBackgroundServices(WebApplicationBuilder builder)
    {
        builder.Services.AddSingleton<RankingService>();
        builder.Services.AddSingleton(TimeProvider.System);
        builder.Services.AddHostedService<RankingSnapshotService>();

        // 멱등 영수증을 보관 기간이 지나면 지운다. 게임 요청과 다투지 않게 한 시간에 한 번, 나눠서 지운다.
        builder.Services.AddHostedService<OperationReceiptCleanup>();

        // 게임 로그는 Log DB에 따로 쌓는다. 적재는 배경에서 배치로 돌고 게임 트랜잭션을 막지 않는다.
        // 치팅 관찰 기록. 게임 로그와 같은 Log DB 를 쓰지만 표와 수명이 다르다.
        builder.Services.AddSingleton<AnomalyRepository>();
        builder.Services.AddSingleton<GameLogWriter>();
        builder.Services.AddHostedService(services => services.GetRequiredService<GameLogWriter>());

        // Field가 종료 중에 마지막 저장을 보낸다. 그 요청이 끝날 틈을 주고 내려간다.
        builder.Services.AddServiceDrainHandler(readinessGrace: TimeSpan.FromSeconds(2));
    }

    /// <summary>
    /// 보상·거래·장비 변경은 Serializable 격리에 기댄다(잠금 읽기·조건부 UPDATE로 이중 방어했지만 안전망은 유지한다).
    /// 낮아져 있으면 조용히 재산이 틀어지기 전에 시작을 거부한다. DB에 닿지 못한 것은 readiness가 따로 다루므로 여기서는 경고만 한다.
    /// </summary>
    public static async Task VerifyWriteIsolationAsync(this WebApplication app)
    {
        try
        {
            var connections = app.Services.GetRequiredService<IRelationalConnectionFactory>();
            await using var gameConnection = await connections.OpenAsync("Game");
            await app.Services.GetRequiredService<IDatabaseDialect>().VerifyWriteIsolationAsync(gameConnection);
        }
        catch (Exception exception) when (exception is not WriteIsolationException)
        {
            Log.Warning(exception, "Write isolation check skipped because the database is unreachable.");
        }
    }
}
