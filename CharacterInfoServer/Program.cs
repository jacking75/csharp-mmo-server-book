using CharacterInfoServer;
using Serilog;
using SharedDiscovery;
using SharedObservability;
using SharedProtocol;
using StackExchange.Redis;

// 설정을 읽기 전에 터지는 시작 실패도 로그로 남긴다.
Log.Logger = new LoggerConfiguration().WriteTo.Console().CreateBootstrapLogger();

try
{
    var builder = WebApplication.CreateBuilder(args);

    var options = builder.Configuration.GetSection("CharacterInfo").Get<CharacterInfoOptions>() ?? new CharacterInfoOptions();
    // 부르는 쪽마다 키를 따로 받는다. 값에 쉼표를 넣으면 회전 중 겹침 기간이다.
    options.AcceptedKeys = InternalKeyRing.FromPairs(builder.Configuration.GetSection("CharacterInfo:InternalKeys").GetChildren()
        .Select(child => new KeyValuePair<string, string>(child.Key, child.Value ?? string.Empty)));
    options.Validate();

    var identity = builder.Configuration.GetSection("ServiceIdentity").Get<ServerIdentityOptions>() ?? new ServerIdentityOptions();
    identity.Validate("character-info", false);

    builder.AddGameServerLogging(identity.ServiceId);
    // 게임 지표는 없고 공통 지표(런타임·요청·서버 간 호출)만 낸다. /metrics는 서비스 포트에 함께 연다.
    builder.AddGameServerMetrics(identity.ServiceId);
    builder.AddGameServerTracing(identity.ServiceId, []);

    // 게임 루프가 없는 서버라 liveness는 "프로세스가 응답하는가"가 전부다.
    // readiness는 Redis만 본다. DBWorker는 이 서버보다 뒤에 뜨므로 여기서 기다리면 기동 순서가 서로를 막는다.
    builder.Services.AddServiceDrain();
    builder.Services.AddHealthChecks()
        // 종료가 시작되면 readiness가 먼저 내려간다.
        .AddDrainCheck()
        .AddServiceCheck<IConnectionMultiplexer>("redis", redis => redis.IsConnected, GameServerHealthChecks.ReadyTag);

    // 월드별 DBWorker 주소는 등록소가 알려 준다. 설정 값은 등록소가 아직 비어 있을 때 쓰는 첫 씨앗이다.
    // CharacterInfo 자신은 등록소에 올리지 않는다 — 월드에 속하지 않는 전역 서비스라 월드별 열쇠에 넣을 자리가 없다.
    var redis = ConnectionMultiplexer.Connect(builder.Configuration["CharacterInfo:Redis"]
        ?? throw new InvalidOperationException("CharacterInfo:Redis is required."));
    using (var startupLoggers = LoggerFactory.Create(logging => logging.AddSerilog()))
    {
        // 등록소는 게임 Redis 와 나눌 수 있고, 여러 대에 이중으로 쓸 수도 있다.
        var registryConnections = ServiceRegistryConnections.Create(
            builder.Configuration[ServiceRegistryConnections.ConfigurationKey], redis, startupLoggers.CreateLogger("discovery"));
        builder.Services.AddSingleton(registryConnections);
        foreach (var world in options.Worlds)
        {
            world.DbWorkerBaseUrl = ServiceDiscoveryExtensions.ResolveAtStartup(
                registryConnections, startupLoggers, world.WorldId, "db-worker", world.DbWorkerBaseUrl);
        }
    }

    builder.Services.AddSingleton(options);
    builder.Services.AddHttpClient(nameof(DbWorkerClient), client => client.Timeout = TimeSpan.FromSeconds(3));
    builder.Services.AddSingleton(identity);
    builder.Services.AddSingleton(new ServerInstance(identity));
    builder.Services.AddSingleton<IConnectionMultiplexer>(redis);
    builder.Services.AddSingleton<DbWorkerClient>();
    builder.Services.AddSingleton<CharacterInfoService>();
    builder.Services.AddServiceDrainHandler(readinessGrace: TimeSpan.FromMilliseconds(500));
    var app = builder.Build();

    app.UseGameServerRequestLogging();
    app.MapGameServerMetrics();
    app.MapGameServerHealthChecks();
    app.MapServiceShutdown(options.AcceptedKeys);

    // 키 비교는 상수 시간으로 한다. 어디까지 맞았는지가 응답 시간으로 새어 나가지 않게.
    // 부르는 쪽이 자기 역할을 밝히고, 그 역할에 배정된 키로만 통과한다.
    bool Authorized(HttpRequest request) => options.AcceptedKeys.Matches(
        request.Headers[InternalSecurity.CallerHeader], request.Headers[InternalSecurity.KeyHeader]);
    IResult Denied() => Results.Unauthorized();

    app.MapPost("/internal/characters/list", async (HttpRequest h, CharacterListRequest r, CharacterInfoService s, CancellationToken t) =>
        !Authorized(h) ? Denied() : Results.Ok(await s.ListAsync(r, t)));
    app.MapPost("/internal/characters/defaults",
        async (HttpRequest h, CharacterDefaultsRequest r, CharacterInfoService s, CancellationToken t) =>
            !Authorized(h) ? Denied() : Results.Ok(await s.DefaultsAsync(r, t)));
    app.MapPost("/internal/characters/create",
        async (HttpRequest h, CharacterCreateRequest r, CharacterInfoService s, CancellationToken t) =>
            !Authorized(h) ? Denied() : Results.Ok(await s.CreateAsync(r, t)));
    app.MapPost("/internal/characters/delete",
        async (HttpRequest h, CharacterDeleteRequest r, CharacterInfoService s, CancellationToken t) =>
            !Authorized(h) ? Denied() : Results.Ok(await s.DeleteAsync(r, t)));
    app.MapPost("/internal/characters/entry", async (HttpRequest h, CharacterEntryRequest r, CharacterInfoService s, CancellationToken t) =>
        !Authorized(h) ? Denied() : Results.Ok(await s.EntryAsync(r, t)));

    // GM 명령은 캐시할 것이 없어 그대로 월드 DBWorker로 넘긴다. 월드 -> DBWorker 지도가 여기에만 있어서 이 서버를 지난다.
    app.MapPost("/internal/gm/character", async (HttpRequest h, GmCharacterRequest r, DbWorkerClient w, CancellationToken t) =>
        !Authorized(h) ? Denied() : Results.Ok(await w.PostAsync<GmCharacterData>(r.WorldId, "/internal/gm/character", r, t)));
    app.MapPost("/internal/gm/item", async (HttpRequest h, GmItemGrantRequest r, DbWorkerClient w, CancellationToken t) =>
        !Authorized(h) ? Denied() : Results.Ok(await w.PostAsync<object>(r.WorldId, "/internal/gm/item", r, t)));
    app.MapPost("/internal/gm/character/transfer",
        async (HttpRequest h, GmCharacterTransferRequest r, DbWorkerClient w, CancellationToken t) =>
            !Authorized(h) ? Denied() : Results.Ok(await w.PostAsync<object>(r.WorldId, "/internal/gm/character/transfer", r, t)));

    app.Run();
}
catch (Exception exception)
{
    Log.Fatal(exception, "CharacterInfo server terminated unexpectedly");
}
finally
{
    Log.CloseAndFlush();
}
