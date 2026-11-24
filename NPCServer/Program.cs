using NPCServer;
using NPCServer.Infrastructure;
using NPCServer.Simulation;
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
    var options = builder.Configuration.GetSection("NPC").Get<NpcOptions>() ?? new();
    options.InternalKey = builder.Configuration["NPC:InternalKey"] ?? options.InternalKey;
    options.AcceptedKeys = InternalKeyRing.FromPairs(builder.Configuration.GetSection("NPC:InternalKeys").GetChildren()
        .Select(child => new KeyValuePair<string, string>(child.Key, child.Value ?? string.Empty)));
    options.Validate();

    var identity = builder.Configuration.GetSection("ServiceIdentity").Get<ServerIdentityOptions>() ?? new ServerIdentityOptions();
    identity.Validate("npc", true);
    if (identity.WorldId != options.WorldId)
    {
        throw new InvalidOperationException("NPC ServiceIdentity world does not match NPC world.");
    }

    builder.AddGameServerLogging(identity.ServiceId);
    // /metrics는 서비스 포트(Urls)에 함께 연다. 프로세스마다 이미 고유한 포트라 충돌이 없다.
    builder.AddGameServerMetrics(identity.ServiceId, NpcMetrics.MeterName);
    builder.AddGameServerTracing(identity.ServiceId, []);

    // F02가 만든 lease 상태가 그대로 readiness다. Standby(다른 인스턴스가 lease를 쥠)나 Faulted면 이 인스턴스는 일하지 않는다.
    // liveness는 lease를 보지 않는다 — 대기 중인 정상 프로세스를 죽이지 않기 위해서다.
    builder.Services.AddServiceDrain();
    builder.Services.AddHealthChecks()
        // 종료가 시작되면 readiness가 먼저 내려간다. 맵 lease 반납은 NpcLoop.StopAsync가 한다.
        .AddDrainCheck()
        .AddServiceCheck<NpcLoop>("npc-lease", loop => loop.Status == NpcLoopStatus.Running, GameServerHealthChecks.ReadyTag);

    // 등록소. NPCServer 도 자기 주소를 알리고 DBWorker 주소를 여기서 찾는다.
    var redis = ConnectionMultiplexer.Connect(options.Redis);
    builder.Services.AddSingleton<IConnectionMultiplexer>(redis);
    using (var startupLoggers = LoggerFactory.Create(logging => logging.AddSerilog()))
    {
        var registryConnections = ServiceRegistryConnections.Create(
            builder.Configuration[ServiceRegistryConnections.ConfigurationKey], redis, startupLoggers.CreateLogger("discovery"));
        builder.Services.AddSingleton(registryConnections);
        options.DbWorkerUrl = ServiceDiscoveryExtensions.ResolveAtStartup(
            registryConnections, startupLoggers, options.WorldId, "db-worker", options.DbWorkerUrl);
    }

    builder.Services.AddServiceDiscovery(new ServiceRegistration
    {
        Role = "npc",
        ServiceId = identity.ServiceId,
        WorldId = options.WorldId,
        MapIds = [.. options.ActiveMapIds],
        HttpBaseUrl = ServiceAddress.Of(builder.Configuration["Urls"], options.AdvertiseHost),
    });

    builder.Services.AddSingleton<NpcMetrics>();
    builder.Services.AddSingleton(options);
    builder.Services.AddSingleton(identity);
    builder.Services.AddSingleton(new ServerInstance(identity));
    builder.Services.AddSingleton(TimeProvider.System);
    builder.Services.AddHttpClient<DbWorkerClient>(client =>
    {
        client.BaseAddress = new Uri(options.DbWorkerUrl);
        client.Timeout = TimeSpan.FromSeconds(3);
    });
    builder.Services.AddSingleton<NpcLoop>();
    builder.Services.AddHostedService(services => services.GetRequiredService<NpcLoop>());
    builder.Services.AddServiceDrainHandler(readinessGrace: TimeSpan.FromMilliseconds(500));

    var app = builder.Build();
    app.UseGameServerRequestLogging();
    app.MapGameServerMetrics();
    app.MapGameServerHealthChecks();
    app.MapServiceShutdown(options.AcceptedKeys);
    app.Run();
}
catch (Exception exception)
{
    Log.Fatal(exception, "NPC server terminated unexpectedly");
}
finally
{
    Log.CloseAndFlush();
}
