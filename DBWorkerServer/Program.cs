using DBWorkerServer;
using Serilog;
using SharedDiscovery;
using SharedObservability;
using SharedPersistence;
using SharedProtocol;
using StackExchange.Redis;

// 설정을 읽기 전에 터지는 시작 실패도 로그로 남긴다.
Log.Logger = new LoggerConfiguration().WriteTo.Console().CreateBootstrapLogger();

try
{
    var builder = WebApplication.CreateBuilder(args);
    builder.Services.AddRelationalPersistence(builder.Configuration);
    var options = builder.Configuration.GetSection("DBWorker").Get<DbWorkerOptions>() ?? new DbWorkerOptions();
    options.AcceptedKeys = InternalKeyRing.FromPairs(builder.Configuration.GetSection("DBWorker:InternalKeys").GetChildren()
        .Select(child => new KeyValuePair<string, string>(child.Key, child.Value ?? string.Empty)));
    options.Validate();
    var identity = builder.Configuration.GetSection("ServiceIdentity").Get<ServerIdentityOptions>() ?? new ServerIdentityOptions();
    identity.Validate("db-worker", true);
    if (identity.WorldId != options.WorldId)
        throw new InvalidOperationException("DBWorker ServiceIdentity world does not match DBWorker world.");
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
    builder.Services.AddSingleton<DbWorkerMetrics>();
    builder.Services.AddSingleton(options);
    builder.Services.AddSingleton(identity);
    builder.Services.AddSingleton(new ServerInstance(identity));
    // 동시 DB 요청 수는 커넥션 풀 상한(RelationalDatabase:MaxPoolSize)을 따른다. 제한기를 통과한 요청이 풀에서 또 줄 서지 않게 하고,
    // 값을 하나만 고치면 둘이 함께 바뀐다. SQLite는 쓰기가 파일 하나에 직렬화되어 동시성을 올려도 줄만 길어지므로 8로 둔다.
    var database = builder.Configuration.GetSection(RelationalDatabaseOptions.SectionName).Get<RelationalDatabaseOptions>() ?? new RelationalDatabaseOptions();
    builder.Services.AddSingleton(new DbRequestLimiter(database.Provider.Equals("Sqlite", StringComparison.OrdinalIgnoreCase) ? 8
        : database.MaxPoolSize > 0 ? database.MaxPoolSize : RelationalDatabaseOptions.ProviderDefaultPoolSize));
    builder.Services.AddScoped<CharacterRepository>();
    builder.Services.AddScoped<NpcRepository>();
    builder.Services.AddScoped<SkillRepository>();
    builder.Services.AddScoped<CombatRepository>();
    builder.Services.AddScoped<GmRepository>();
    builder.Services.AddScoped<SocialRepository>();
    builder.Services.AddScoped<EconomyRepository>();
    builder.Services.AddScoped<QuestRepository>();
    // 랭킹은 Redis Sorted Set 이 주인이다. 주기 스냅샷은 배경 서비스가 뜬다.
    var redis = ConnectionMultiplexer.Connect(options.Redis);
    builder.Services.AddSingleton<IConnectionMultiplexer>(redis);
    // 등록소. 이 월드의 DBWorker 주소를 Field·Gateway·NPC·CharacterInfo 가 여기서 찾는다.
    // 등록소는 게임 Redis 와 나눌 수 있고, 여러 대에 이중으로 쓸 수도 있다.
    using (var startupLoggers = LoggerFactory.Create(logging => logging.AddSerilog()))
        builder.Services.AddSingleton(ServiceRegistryConnections.Create(
            builder.Configuration[ServiceRegistryConnections.ConfigurationKey], redis, startupLoggers.CreateLogger("discovery")));
    builder.Services.AddServiceDiscovery(new ServiceRegistration
    {
        Role = "db-worker",
        ServiceId = identity.ServiceId,
        WorldId = options.WorldId,
        HttpBaseUrl = ServiceAddress.Of(builder.Configuration["Urls"], options.AdvertiseHost),
    });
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
    var app = builder.Build();

    app.UseGameServerRequestLogging("/internal/npcs/owner");
    app.MapGameServerMetrics();
    app.MapGameServerHealthChecks();
    app.MapServiceShutdown(options.AcceptedKeys);

    // 보상·거래·장비 변경은 Serializable 격리에 기댄다(잠금 읽기·조건부 UPDATE로 이중 방어했지만 안전망은 유지한다).
    // 낮아져 있으면 조용히 재산이 틀어지기 전에 시작을 거부한다. DB에 닿지 못한 것은 readiness가 따로 다루므로 여기서는 경고만 한다.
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

    var metrics = app.Services.GetRequiredService<DbWorkerMetrics>();
    // 무인증 요청은 DB를 쓰지 않으므로 한정된 DB 슬롯을 점유할 이유가 없다.
    bool Authorized(HttpRequest request) => options.AcceptedKeys.Matches(
        request.Headers[InternalSecurity.CallerHeader], request.Headers[InternalSecurity.KeyHeader]);
    // 키가 맞아도 아무 경로나 부를 수 있으면 안 된다. 인터넷에 노출된 Gateway 하나가 탈취되었을 때
    // 아이템 지급·캐릭터 이관·캐릭터 생성·삭제·우편 발송까지 번지지 않게, 특권 경로는 부를 수 있는 역할을 좁힌다.
    bool AllowedFor(HttpRequest request)
    {
        string caller = request.Headers[InternalSecurity.CallerHeader].ToString();
        if (caller == InternalSecurity.OperatorRole) return true;
        if (request.Path.StartsWithSegments("/internal/gm") || request.Path.StartsWithSegments("/internal/characters"))
            return caller == "character-info";
        if (request.Path.StartsWithSegments("/internal/mail/send")) return false;
        return true;
    }
    app.Use(async (context, next) =>
    {
        if (!context.Request.Path.StartsWithSegments("/internal")
            || !HttpMethods.IsPost(context.Request.Method))
        {
            await next();
            return;
        }

        if (!Authorized(context.Request))
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return;
        }

        if (!AllowedFor(context.Request))
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }

        var limiter = context.RequestServices.GetRequiredService<DbRequestLimiter>();
        if (!limiter.TryEnter(out var lease))
        {
            metrics.LimiterRejected();
            context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
            await context.Response.WriteAsJsonAsync(new { result = (int)CharacterServiceResult.Overloaded });
            return;
        }

        using (lease)
        {
            await next();
        }
    });

    // 키 비교는 상수 시간으로 한다. 어디까지 맞았는지가 응답 시간으로 새어 나가지 않게.
    bool Valid(HttpRequest request, int world) => Authorized(request) && world == options.WorldId;
    IResult UnauthorizedOrWorld(HttpRequest request, int world) => !Authorized(request) ? Results.Unauthorized() : Results.Ok(new { result = (int)CharacterServiceResult.WorldMismatch });

    app.MapPost("/internal/characters/list", async (HttpRequest http, CharacterListRequest request, CharacterRepository repository, CancellationToken token) =>
        !Valid(http, request.WorldId) ? UnauthorizedOrWorld(http, request.WorldId) : Results.Ok(await repository.ListAsync(request.AccountId, token)));
    app.MapPost("/internal/characters/defaults", async (HttpRequest http, CharacterDefaultsRequest request, CharacterRepository repository, CancellationToken token) =>
        !Valid(http, request.WorldId) ? UnauthorizedOrWorld(http, request.WorldId) : Results.Ok(await repository.DefaultsAsync(token)));
    app.MapPost("/internal/characters/create", async (HttpRequest http, CharacterCreateRequest request, CharacterRepository repository, CancellationToken token) =>
        !Valid(http, request.WorldId) ? UnauthorizedOrWorld(http, request.WorldId) : Results.Ok(await repository.CreateAsync(request, token)));
    app.MapPost("/internal/characters/delete", async (HttpRequest http, CharacterDeleteRequest request, CharacterRepository repository, CancellationToken token) =>
        !Valid(http, request.WorldId) ? UnauthorizedOrWorld(http, request.WorldId) : Results.Ok(await repository.DeleteAsync(request, token)));
    app.MapPost("/internal/characters/entry", async (HttpRequest http, CharacterEntryRequest request, CharacterRepository repository, CancellationToken token) =>
        !Valid(http, request.WorldId) ? UnauthorizedOrWorld(http, request.WorldId) : Results.Ok(await repository.EntryAsync(request, token)));
    app.MapPost("/internal/runtime/acquire", async (HttpRequest http, RuntimeAcquireRequest request, CharacterRepository repository, CancellationToken token) =>
        !Valid(http, request.WorldId) ? UnauthorizedOrWorld(http, request.WorldId) : Results.Ok(await repository.AcquireAsync(request, token)));
    app.MapPost("/internal/runtime/save", async (HttpRequest http, RuntimeSaveRequest request, CharacterRepository repository, CancellationToken token) =>
        !Valid(http, request.WorldId) ? UnauthorizedOrWorld(http, request.WorldId) : Results.Ok(await repository.SaveAsync(request, token)));
    app.MapPost("/internal/runtime/release", async (HttpRequest http, RuntimeLeaseRequest request, CharacterRepository repository, CancellationToken token) =>
        !Valid(http, request.WorldId) ? UnauthorizedOrWorld(http, request.WorldId) : Results.Ok(await repository.ReleaseAsync(request, token)));
    app.MapPost("/internal/equipment/load", async (HttpRequest http, EquipmentLoadRequest request, CharacterRepository repository, CancellationToken token) =>
        !Valid(http, request.WorldId) ? UnauthorizedOrWorld(http, request.WorldId) : Results.Ok(await repository.LoadEquipmentAsync(request, token)));
    app.MapPost("/internal/equipment/change", async (HttpRequest http, EquipmentSaveRequest request, CharacterRepository repository, CancellationToken token) =>
        !Valid(http, request.WorldId) ? UnauthorizedOrWorld(http, request.WorldId) : Results.Ok(await repository.ChangeEquipmentAsync(request, token)));
    app.MapPost("/internal/npcs/acquire", async (HttpRequest http, NpcLeaseRequest request, NpcRepository repository, CancellationToken token) => !Valid(http, request.WorldId) ? UnauthorizedOrWorld(http, request.WorldId) : Results.Ok(await repository.AcquireAsync(request, token)));
    app.MapPost("/internal/npcs/renew", async (HttpRequest http, NpcLeaseRequest request, NpcRepository repository, CancellationToken token) => !Valid(http, request.WorldId) ? UnauthorizedOrWorld(http, request.WorldId) : Results.Ok(await repository.RenewAsync(request, token)));
    app.MapPost("/internal/npcs/load", async (HttpRequest http, NpcLeaseRequest request, NpcRepository repository, CancellationToken token) => !Valid(http, request.WorldId) ? UnauthorizedOrWorld(http, request.WorldId) : Results.Ok(await repository.LoadAsync(request, token)));
    app.MapPost("/internal/npcs/save", async (HttpRequest http, NpcSaveRequest request, NpcRepository repository, CancellationToken token) => !Valid(http, request.WorldId) ? UnauthorizedOrWorld(http, request.WorldId) : Results.Ok(await repository.SaveAsync(request, token)));
    app.MapPost("/internal/npcs/release", async (HttpRequest http, NpcLeaseRequest request, NpcRepository repository, CancellationToken token) => !Valid(http, request.WorldId) ? UnauthorizedOrWorld(http, request.WorldId) : Results.Ok(await repository.ReleaseAsync(request, token)));
    app.MapPost("/internal/npcs/owner", async (HttpRequest http, NpcLeaseRequest request, NpcRepository repository, CancellationToken token) => !Valid(http, request.WorldId) ? UnauthorizedOrWorld(http, request.WorldId) : Results.Ok(await repository.OwnerAsync(request.MapId, token)));
    app.MapPost("/internal/skills/list", async (HttpRequest http, SkillCatalogRequest request, SkillRepository repository, CancellationToken token) => !Valid(http, request.WorldId) ? UnauthorizedOrWorld(http, request.WorldId) : Results.Ok(await repository.ListAsync(token)));
    app.MapPost("/internal/npcs/spawns", async (HttpRequest http, NpcSpawnCatalogRequest request, NpcRepository repository, CancellationToken token) => !Valid(http, request.WorldId) ? UnauthorizedOrWorld(http, request.WorldId) : Results.Ok(await repository.SpawnsAsync(request, token)));
    app.MapPost("/internal/combat/catalog", async (HttpRequest http, CombatCatalogRequest request, CombatRepository repository, CancellationToken token) => !Valid(http, request.WorldId) ? UnauthorizedOrWorld(http, request.WorldId) : Results.Ok(await repository.CatalogAsync(token)));
    app.MapPost("/internal/combat/reward", async (HttpRequest http, CombatRewardRequest request, CombatRepository repository, CancellationToken token) => !Valid(http, request.WorldId) ? UnauthorizedOrWorld(http, request.WorldId) : Results.Ok(await repository.RewardAsync(request, token)));
    app.MapPost("/internal/items/discard", async (HttpRequest http, ItemDiscardRequest request, CombatRepository repository, CancellationToken token) => !Valid(http, request.WorldId) ? UnauthorizedOrWorld(http, request.WorldId) : Results.Ok(await repository.DiscardAsync(request, token)));
    // 친구·길드. 명령마다 현재 상태 전체를 돌려준다.
    app.MapPost("/internal/social/command", async (HttpRequest http, SocialCommandRequestData request, SocialRepository repository, CancellationToken token) =>
        !Valid(http, request.WorldId) ? UnauthorizedOrWorld(http, request.WorldId) : Results.Ok(await repository.ExecuteAsync(request, token)));

    // 상점·우편·거래. 값은 서버가 정하고, 교환은 한 트랜잭션이며, CommandId 로 멱등하다.
    app.MapPost("/internal/shop/command", async (HttpRequest http, ShopCommandRequestData request, EconomyRepository repository, CancellationToken token) =>
        !Valid(http, request.WorldId) ? UnauthorizedOrWorld(http, request.WorldId) : Results.Ok(await repository.ShopAsync(request, token)));
    app.MapPost("/internal/mail/list", async (HttpRequest http, MailListRequestData request, EconomyRepository repository, CancellationToken token) =>
        !Valid(http, request.WorldId) ? UnauthorizedOrWorld(http, request.WorldId) : Results.Ok(await repository.MailListAsync(request, token)));
    app.MapPost("/internal/mail/claim", async (HttpRequest http, MailClaimRequestData request, EconomyRepository repository, CancellationToken token) =>
        !Valid(http, request.WorldId) ? UnauthorizedOrWorld(http, request.WorldId) : Results.Ok(await repository.MailClaimAsync(request, token)));
    app.MapPost("/internal/mail/send", async (HttpRequest http, MailSendRequestData request, EconomyRepository repository, CancellationToken token) =>
        !Valid(http, request.WorldId) ? UnauthorizedOrWorld(http, request.WorldId) : Results.Ok(await repository.MailSendAsync(request, token)));
    app.MapPost("/internal/trade/settle", async (HttpRequest http, TradeSettleRequestData request, EconomyRepository repository, CancellationToken token) =>
        !Valid(http, request.WorldId) ? UnauthorizedOrWorld(http, request.WorldId) : Results.Ok(await repository.TradeSettleAsync(request, token)));

    // 퀘스트. 진행도는 처치 보상 트랜잭션이 함께 올린다.
    app.MapPost("/internal/quests/list", async (HttpRequest http, QuestListRequestData request, QuestRepository repository, CancellationToken token) =>
        !Valid(http, request.WorldId) ? UnauthorizedOrWorld(http, request.WorldId) : Results.Ok(await repository.ListAsync(request, token)));
    app.MapPost("/internal/quests/accept", async (HttpRequest http, QuestCommandRequestData request, QuestRepository repository, CancellationToken token) =>
        !Valid(http, request.WorldId) ? UnauthorizedOrWorld(http, request.WorldId) : Results.Ok(await repository.AcceptAsync(request, token)));
    app.MapPost("/internal/quests/complete", async (HttpRequest http, QuestCommandRequestData request, QuestRepository repository, CancellationToken token) =>
        !Valid(http, request.WorldId) ? UnauthorizedOrWorld(http, request.WorldId) : Results.Ok(await repository.CompleteAsync(request, token)));

    // 랭킹.
    app.MapPost("/internal/ranking/query", async (HttpRequest http, RankingQueryRequest request, RankingService ranking, CancellationToken token) =>
        !Valid(http, request.WorldId) ? UnauthorizedOrWorld(http, request.WorldId) : Results.Ok(await ranking.QueryAsync(request, token)));

    // GM 명령. 감사 로그는 명령을 받은 LoginServer 쪽이 남긴다 - 누가 시켰는지는 거기만 안다.
    app.MapPost("/internal/gm/character", async (HttpRequest http, GmCharacterRequest request, GmRepository repository, CancellationToken token) =>
        !Valid(http, request.WorldId) ? UnauthorizedOrWorld(http, request.WorldId) : Results.Ok(await repository.CharacterAsync(request, token)));
    app.MapPost("/internal/gm/item", async (HttpRequest http, GmItemGrantRequest request, GmRepository repository, CancellationToken token) =>
        !Valid(http, request.WorldId) ? UnauthorizedOrWorld(http, request.WorldId) : Results.Ok(await repository.GrantItemAsync(request, token)));
    // 계정 이관. 접속 중인 캐릭터는 거절한다 — 그 판단은 저장소가 writer lease 로 한다.
    app.MapPost("/internal/gm/character/transfer", async (HttpRequest http, GmCharacterTransferRequest request, GmRepository repository, CancellationToken token) =>
        !Valid(http, request.WorldId) ? UnauthorizedOrWorld(http, request.WorldId) : Results.Ok(await repository.TransferCharacterAsync(request, token)));
    // DB가 없는 서버(Gateway·Field)가 게임 로그를 보내는 자리다. 큐에 넣고 바로 답한다.
    // 사람답지 않은 조작을 봤다는 보고. 제재가 아니라 관찰이고, 검토 목록의 재료가 된다.
    app.MapPost("/internal/anomaly/report", async (HttpRequest http, AnomalyReportRequest request, AnomalyRepository anomalies, CancellationToken token) =>
    {
        if (!Valid(http, request.WorldId)) return UnauthorizedOrWorld(http, request.WorldId);
        return await anomalies.ReportAsync(request, token) ? Results.Ok(new { result = 0 }) : Results.BadRequest();
    });
    app.MapPost("/internal/logs/append", (HttpRequest http, GameLogAppendRequest request, GameLogWriter logs) =>
    {
        if (!Valid(http, request.WorldId)) return UnauthorizedOrWorld(http, request.WorldId);
        if (request.Events.Count > 500) return Results.BadRequest();
        return Results.Ok(new { accepted = logs.Enqueue(request.Events) });
    });
    app.Run();
}
catch (Exception exception)
{
    Log.Fatal(exception, "DBWorker server terminated unexpectedly");
}
finally
{
    Log.CloseAndFlush();
}
