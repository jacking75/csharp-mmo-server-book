using FieldServer;
using FieldServer.Infrastructure;
using FieldServer.World;
using FieldServer.Networking;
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
    var options = builder.Configuration.GetSection("Field").Get<FieldOptions>() ?? new FieldOptions();
    options.Validate();

    var identity = builder.Configuration.GetSection("ServiceIdentity").Get<ServerIdentityOptions>() ?? new ServerIdentityOptions();
    identity.Validate("field", true);
    if (identity.WorldId != options.WorldId)
    {
        throw new InvalidOperationException("Field ServiceIdentity world does not match Field world.");
    }

    // 부르는 쪽마다 키를 따로 받는다. Field 를 부르는 것은 Gateway 와 배포 도구(ops) 둘뿐이다.
    var acceptedKeys = InternalKeyRing.FromPairs(builder.Configuration.GetSection("Field:InternalKeys").GetChildren()
        .Select(child => new KeyValuePair<string, string>(child.Key, child.Value ?? string.Empty)))
        .RequireCallers("Field:InternalKeys", "gateway", InternalSecurity.OperatorRole);
    builder.Services.AddSingleton(acceptedKeys);

    builder.AddGameServerLogging(identity.ServiceId);
    // /metrics는 서비스 포트(Urls)에 함께 연다. 프로세스마다 이미 고유한 포트라 충돌이 없다.
    builder.AddGameServerMetrics(identity.ServiceId, FieldMetrics.MeterName);
    // 추적은 입장·전이 같은 요청-응답 경로만 본다.
    builder.AddGameServerTracing(identity.ServiceId, []);

    // 50ms 틱이 이만큼 한 번도 돌지 않았다면 프로세스는 살아 있어도 게임은 멈춘 것이다.
    var tickTolerance = TimeSpan.FromSeconds(5);
    // liveness는 로직 스레드의 틱만, readiness는 거기에 DBWorker까지 본다.
    // 첫 틱은 기동 후 50ms 안에 돌므로 "아직 틱이 없음"(SinceLastTick이 null)에 유예를 따로 두지 않는다.
    builder.Services.AddServiceDrain();
    builder.Services.AddHealthChecks()
        .AddServiceCheck<FieldRuntime>("field-tick", runtime => runtime.SinceLastTick <= tickTolerance,
            GameServerHealthChecks.LiveTag, GameServerHealthChecks.ReadyTag)
        .AddServiceCheck<DbWorkerClient>("db-worker", (client, token) => client.IsReachableAsync(token),
            GameServerHealthChecks.ReadyTag)
        // 표(스킬·전투·NPC 배치)를 못 읽은 Field는 잘못된 게임을 제공하므로 서비스에 들이지 않는다.
        .AddServiceCheck<FieldRuntime>("catalogs", runtime => runtime.CatalogsReady, GameServerHealthChecks.ReadyTag)
        // 종료가 시작되면 readiness가 먼저 내려간다.
        .AddDrainCheck();
    // 접속자 전원을 저장하고 lease를 반납하는 데 기본 종료 시한(5초)으로는 모자란다. 인원에 따라 운영자가 정한다.
    builder.Services.Configure<HostOptions>(host => host.ShutdownTimeout = TimeSpan.FromSeconds(options.ShutdownTimeoutSeconds));

    // 서버 간 링크의 TLS. 설정하지 않으면 기동을 거부한다(Security:AllowPlaintext=true로 평문을 명시한 경우만 예외).
    var tls = builder.Configuration.GetSection("InternalTls").Get<InternalTlsOptions>() ?? new InternalTlsOptions();
    tls.Validate();
    TransportSecurity.Require("InternalTls (Gateway-Field link)", tls.Enabled,
        builder.Configuration.GetValue<bool>(TransportSecurity.AllowPlaintextKey));
    builder.Services.AddSingleton(tls);

    // 등록소. Field 는 자기 주소를 알리고, DBWorker 주소를 여기서 찾는다.
    // 설정에 적힌 DbWorkerUrl 은 등록소가 아직 아무것도 모를 때 쓰는 첫 씨앗이다.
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

    // 등록소에 점유율을 함께 싣는다. 입장 등록소가 그 값을 아는 유일한 자리다.
    builder.Services.AddSingleton<SharedDiscovery.IServiceLoadProbe>(services => services.GetRequiredService<AdmissionRegistry>());
    builder.Services.AddServiceDiscovery(new ServiceRegistration
    {
        Role = "field",
        ServiceId = identity.ServiceId,
        WorldId = options.WorldId,
        ChannelId = options.ChannelId,
        MapIds = [.. options.ServedMapIds],
        HttpBaseUrl = ServiceAddress.Of(builder.Configuration["Urls"], options.AdvertiseHost),
        TcpHost = options.AdvertiseHost,
        TcpPort = options.GameTcpPort,
    });

    builder.Services.AddSingleton<FieldMetrics>();
    builder.Services.AddSingleton(options);
    builder.Services.AddSingleton(identity);
    builder.Services.AddSingleton(new ServerInstance(identity));
    builder.Services.AddSingleton(TimeProvider.System);
    builder.Services.AddSingleton<FieldWorld>();
    builder.Services.AddSingleton<AoiPublisher>();
    builder.Services.AddSingleton<SkillCatalog>();
    builder.Services.AddSingleton<StatCatalog>();
    builder.Services.AddSingleton<NpcTypeCatalog>();
    builder.Services.AddSingleton<AdmissionRegistry>();
    builder.Services.AddHttpClient<DbWorkerClient>((services, client) =>
    {
        var field = services.GetRequiredService<FieldOptions>();
        if (!Uri.TryCreate(field.DbWorkerUrl, UriKind.Absolute, out var uri))
        {
            throw new InvalidOperationException("Field:DbWorkerUrl is invalid.");
        }

        client.BaseAddress = uri;
        client.Timeout = TimeSpan.FromSeconds(3);
    });

    // 게임 로그는 DBWorker로 보낸다. Field는 Log DB에 직접 붙지 않는다 — DB 접속은 DBWorker 한 곳으로 모은다.
    builder.Services.AddSingleton(new GameLogOptions
    {
        DbWorkerUrl = options.DbWorkerUrl,
        InternalKey = options.DbWorkerInternalKey,
        CallerRole = "field",
        WorldId = options.WorldId,
    });
    // 큐를 하나만 두어야 하므로 타입 클라이언트(transient)가 아니라 이름 있는 클라이언트 + 싱글턴으로 만든다.
    builder.Services.AddHttpClient(nameof(GameLogClient), client =>
    {
        client.BaseAddress = new Uri(options.DbWorkerUrl);
        client.Timeout = TimeSpan.FromSeconds(3);
    });
    builder.Services.AddSingleton(services => new GameLogClient(
        services.GetRequiredService<IHttpClientFactory>().CreateClient(nameof(GameLogClient)),
        services.GetRequiredService<GameLogOptions>(),
        services.GetRequiredService<ILogger<GameLogClient>>()));

    // 로직 스레드의 일감 줄. 로직 스레드(FieldRuntime)와 DB 스레드(DbOperationProcessor)가 함께 쓴다.
    builder.Services.AddSingleton<LogicQueue>();
    builder.Services.AddSingleton<FieldRuntime>();
    builder.Services.AddSingleton<DbOperationProcessor>();
    builder.Services.AddHostedService(services => services.GetRequiredService<GameLogClient>());
    builder.Services.AddHostedService(services => services.GetRequiredService<DbOperationProcessor>());
    builder.Services.AddHostedService(services => services.GetRequiredService<FieldRuntime>());
    builder.Services.AddHostedService<FieldGameServer>();
    // 마지막에 등록해야 가장 먼저 멈춘다 — 로직 스레드와 DB 스레드가 아직 살아 있을 때 저장해야 하기 때문이다.
    builder.Services.AddServiceDrainHandler(
        host => host.GetRequiredService<FieldRuntime>().DrainAsync,
        // Gateway가 renew 응답으로 이 Field의 이탈을 알아차릴 틈을 준다(FieldRenewIntervalSeconds보다 짧게).
        readinessGrace: TimeSpan.FromMilliseconds(500));

    var app = builder.Build();
    app.UseGameServerRequestLogging();
    app.MapGameServerMetrics();
    app.MapGameServerHealthChecks();
    app.MapServiceShutdown(acceptedKeys);
    MapInternalEndpoints(app, acceptedKeys);
    app.Run();
}
catch (Exception exception)
{
    Log.Fatal(exception, "Field server terminated unexpectedly");
}
finally
{
    Log.CloseAndFlush();
}

// Gateway 와 배포 도구가 부르는 내부 HTTP 경로.
static void MapInternalEndpoints(WebApplication app, InternalKeyRing acceptedKeys)
{
    // 키 비교는 상수 시간으로 한다. 어디까지 맞았는지가 응답 시간으로 새어 나가지 않게.
    bool Authorized(HttpRequest request) => acceptedKeys.Matches(
        request.Headers[InternalSecurity.CallerHeader], request.Headers[InternalSecurity.KeyHeader]);

    app.MapPost("/internal/field/join", async (HttpRequest request, FieldJoinRequest join, FieldRuntime runtime, CancellationToken token) =>
    {
        if (!Authorized(request))
        {
            return Results.Unauthorized();
        }

        if (!IsValid(join))
        {
            return Results.BadRequest();
        }

        return Results.Ok(await runtime.JoinAsync(join, token));
    });

    app.MapPost("/internal/field/leave", async (
        HttpRequest request, FieldLeaveRequest leave, FieldRuntime runtime, CancellationToken token) =>
    {
        if (!Authorized(request))
        {
            return Results.Unauthorized();
        }

        if (!IsGuid(leave.GatewayInstanceId) || !IsGuid(leave.AdmissionId))
        {
            return Results.BadRequest();
        }

        return await runtime.LeaveAsync(leave.GatewayInstanceId, leave.AdmissionId, token)
            ? Results.Ok(new { result = 0 }) : Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
    });

    app.MapPost("/internal/field/resume", async (
        HttpRequest request, FieldResumeRequest resume, FieldRuntime runtime, CancellationToken token) =>
    {
        if (!Authorized(request))
        {
            return Results.Unauthorized();
        }

        if (!IsGuid(resume.GatewayInstanceId) || !IsGuid(resume.AdmissionId) || string.IsNullOrWhiteSpace(resume.SessionId))
        {
            return Results.BadRequest();
        }

        var resumed = await runtime.ResumeAsync(resume, token);
        return resumed is null ? Results.StatusCode(StatusCodes.Status409Conflict) : Results.Ok(resumed);
    });

    // GM이 DB를 직접 바꿨다. 들고 있는 사본을 다시 읽는다.
    app.MapPost("/internal/field/refresh", async (
        HttpRequest request, FieldRefreshRequest refresh, FieldRuntime runtime, CancellationToken token) =>
    {
        if (!Authorized(request))
        {
            return Results.Unauthorized();
        }

        if (!IsGuid(refresh.GatewayInstanceId) || !IsGuid(refresh.AdmissionId))
        {
            return Results.BadRequest();
        }

        return await runtime.RefreshInventoryAsync(refresh, token)
            ? Results.Ok(new { result = 0 }) : Results.StatusCode(StatusCodes.Status409Conflict);
    });

    // 파티가 바뀌었다. Field는 Redis를 보지 않으므로 명단은 이 경로로만 들어온다.
    app.MapPost("/internal/field/party", async (
        HttpRequest request, FieldPartyRequest party, FieldRuntime runtime, CancellationToken token) =>
    {
        if (!Authorized(request))
        {
            return Results.Unauthorized();
        }

        if (!IsGuid(party.GatewayInstanceId) || !IsGuid(party.AdmissionId) || party.MemberCharacterIds.Count > 8)
        {
            return Results.BadRequest();
        }

        return await runtime.SetPartyAsync(party, token)
            ? Results.Ok(new { result = 0 }) : Results.StatusCode(StatusCodes.Status409Conflict);
    });

    app.MapPost("/internal/field/teleport",
        async (HttpRequest request, FieldTeleportRequest teleport, FieldRuntime runtime, CancellationToken token) =>
    {
        if (!Authorized(request))
        {
            return Results.Unauthorized();
        }

        if (!IsGuid(teleport.GatewayInstanceId) || !IsGuid(teleport.AdmissionId) || teleport.MapId <= 0
            || !float.IsFinite(teleport.X) || !float.IsFinite(teleport.Y))
        {
            return Results.BadRequest();
        }

        return await runtime.TeleportAsync(teleport, token)
            ? Results.Ok(new { result = 0 }) : Results.StatusCode(StatusCodes.Status409Conflict);
    });

    app.MapPost("/internal/field/renew", (HttpRequest request, FieldRenewRequest renew, AdmissionRegistry registry) =>
    {
        if (!Authorized(request))
        {
            return Results.Unauthorized();
        }

        if (!IsGuid(renew.GatewayInstanceId) || renew.AdmissionIds.Count > 200
            || renew.AdmissionIds.Distinct().Count() != renew.AdmissionIds.Count || renew.AdmissionIds.Any(id => !IsGuid(id)))
        {
            return Results.BadRequest();
        }

        return Results.Ok(registry.Renew(renew.GatewayInstanceId, renew.AdmissionIds));
    });

    // 주인 Gateway 교체. 내려가는 Gateway 가 남긴 기록을 집은 쪽이 부른다.
    app.MapPost("/internal/field/handover",
        async (HttpRequest request, FieldHandoverRequest handover, FieldRuntime runtime, CancellationToken token) =>
    {
        if (!Authorized(request) || !IsGuid(handover.GatewayInstanceId) || !IsGuid(handover.PreviousGatewayInstanceId)
            || !IsGuid(handover.AdmissionId) || string.IsNullOrWhiteSpace(handover.SessionId))
        {
            return Results.Unauthorized();
        }

        var response = await runtime.HandoverAsync(handover, token);
        return response is null ? Results.StatusCode(StatusCodes.Status409Conflict) : Results.Ok(response);
    });

    app.MapPost("/internal/field/transfer/prepare",
        async (HttpRequest request, FieldTransferPrepareRequest transfer, FieldRuntime runtime, CancellationToken token) =>
    {
        if (!Authorized(request))
        {
            return Results.Unauthorized();
        }

        return await runtime.PrepareTransferAsync(transfer, token) ? Results.Ok(new { result = 0 }) : Results.BadRequest();
    });

    app.MapPost("/internal/field/transfer/commit",
        async (HttpRequest request, FieldTransferCommitRequest transfer, FieldRuntime runtime, CancellationToken token) =>
    {
        if (!Authorized(request) || !IsValidTransfer(transfer))
        {
            return Results.Unauthorized();
        }

        return await runtime.CommitTransferAsync(transfer, token)
            ? Results.Ok(new { result = 0 }) : Results.StatusCode(StatusCodes.Status409Conflict);
    });

    app.MapPost("/internal/field/transfer/cancel",
        async (HttpRequest request, FieldTransferCommitRequest transfer, FieldRuntime runtime, CancellationToken token) =>
    {
        if (!Authorized(request) || !IsValidTransfer(transfer))
        {
            return Results.Unauthorized();
        }

        return await runtime.CancelTransferAsync(transfer, token)
            ? Results.Ok(new { result = 0 }) : Results.StatusCode(StatusCodes.Status409Conflict);
    });

    app.MapPost("/internal/field/transfer/activate",
        async (HttpRequest request, FieldTransferCommitRequest transfer, FieldRuntime runtime, CancellationToken token) =>
    {
        if (!Authorized(request) || !IsValidTransfer(transfer))
        {
            return Results.Unauthorized();
        }

        var join = new FieldJoinRequest
        {
            GatewayInstanceId = transfer.GatewayInstanceId,
            SessionId = transfer.SessionId,
            AdmissionId = transfer.AdmissionId,
            AccountId = transfer.AccountId,
            CharacterId = transfer.CharacterId,
            NickName = transfer.NickName,
            WorldId = transfer.WorldId,
            ChannelId = transfer.ChannelId,
            MapId = transfer.TargetMapId,
            AccountAdmissionId = transfer.AdmissionId,
            RouteEpoch = transfer.RouteEpoch,
        };
        return Results.Ok(await runtime.ActivateTransferAsync(transfer, join, token));
    });
}

static bool IsValid(FieldJoinRequest request) => request.AccountId > 0 && request.CharacterId > 0
    && !string.IsNullOrWhiteSpace(request.SessionId) && request.MapId > 0 && !string.IsNullOrWhiteSpace(request.AccountAdmissionId)
    && request.NickName is { Length: > 0 and <= 32 } && IsGuid(request.GatewayInstanceId) && IsGuid(request.AdmissionId);

static bool IsValidTransfer(FieldTransferCommitRequest transfer)
    => IsGuid(transfer.TransferId) && IsGuid(transfer.GatewayInstanceId) && IsGuid(transfer.AdmissionId);

static bool IsGuid(string value) => Guid.TryParseExact(value, "N", out _);
