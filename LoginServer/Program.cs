using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.RateLimiting;
using LoginServer.Api;
using LoginServer.Api.Middleware;
using LoginServer.Application;
using LoginServer.Application.Ports;
using LoginServer.Application.Services;
using LoginServer.Infrastructure.Database;
using LoginServer.Infrastructure.CharacterInfo;
using LoginServer.Infrastructure.MasterData;
using LoginServer.Infrastructure.Ops;
using LoginServer.Infrastructure.Redis;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Serilog;
using SharedObservability;
using SharedPersistence;
using SharedProtocol;
using StackExchange.Redis;

// 설정을 읽기 전에 터지는 시작 실패도 로그로 남긴다.
Log.Logger = new LoggerConfiguration().WriteTo.Console().CreateBootstrapLogger();

try
{
    var builder = WebApplication.CreateBuilder(args);
    var configuration = builder.Configuration;

    var identity = configuration.GetSection("ServiceIdentity").Get<ServerIdentityOptions>() ?? new ServerIdentityOptions();
    identity.Validate("login", false);
    var shutdownKeys = ReadShutdownKeys(configuration);
    var serverAddress = ConfigureClientTls(builder);
    RequireSecrets(configuration);

    AddObservability(builder, identity);
    builder.Services.AddSingleton(identity);
    builder.Services.AddSingleton(new ServerInstance(identity));

    builder.Services.Configure<DbConfig>(configuration.GetSection(nameof(DbConfig)));
    // 정원과 강제 업데이트 기준. 운영이 값만 바꿔서 다루는 것들이라 설정으로 둔다.
    builder.Services.AddSingleton(
        configuration.GetSection(ClientAccessOptions.SectionName).Get<ClientAccessOptions>() ?? new ClientAccessOptions());
    builder.Services.AddRelationalPersistence(configuration);

    AddInfrastructure(builder.Services, configuration);
    AddApplicationServices(builder.Services);

    // 인증 미들웨어와 모델 바인더가 본문을 각각 읽는다. 어느 한쪽만 중복 키를 허용하면
    // 인증한 AccountId와 유스케이스가 쓰는 AccountId가 달라질 수 있다.
    builder.Services.AddControllers()
        .AddJsonOptions(options => options.JsonSerializerOptions.AllowDuplicateProperties = false);

    AddRateLimiting(builder.Services, configuration);

    // 처리 중인 HTTP 요청이 끝날 틈을 주고 내려간다. 상태를 들고 있지 않으므로 마무리 작업은 없다.
    builder.Services.AddServiceDrainHandler(readinessGrace: TimeSpan.FromMilliseconds(500));

    var app = builder.Build();

    app.UseGameServerRequestLogging();
    app.UseRouting();
    // 엔드포인트별 제한은 라우팅 뒤에서만 메타데이터를 볼 수 있다. 인증을 먼저 끝내야
    // 잘못된 토큰이 정상 사용자의 SSE 동시 접속 슬롯을 소비하지 않는다.
    app.UseMiddleware<CheckAuthenticatedUser>();
    app.UseRateLimiter();
    app.MapControllers();
    app.MapGameServerMetrics();
    app.MapGameServerHealthChecks();
    app.MapServiceShutdown(shutdownKeys);

    // 시작 시 마스터 데이터 적재
    app.Services.GetRequiredService<MasterDataProvider>().Init();

    app.Run(serverAddress);
}
catch (Exception ex)
{
    Log.Fatal(ex, "server terminated unexpectedly");
}
finally
{
    Log.CloseAndFlush();
}

static InternalKeyRing ReadShutdownKeys(IConfiguration configuration)
{
    var pairs = configuration.GetSection("Login:InternalKeys").GetChildren()
        .Select(child => new KeyValuePair<string, string>(child.Key, child.Value ?? string.Empty));

    return InternalKeyRing.FromPairs(pairs)
        .RequireCallers("Login:InternalKeys", InternalSecurity.OperatorRole);
}

// 클라이언트-Login 구간의 HTTPS 설정을 검증하고 Kestrel에 인증서를 건다. 서비스 주소를 돌려준다.
static string ConfigureClientTls(WebApplicationBuilder builder)
{
    var configuration = builder.Configuration;
    var tls = configuration.GetSection("LoginTls").Get<InternalTlsOptions>() ?? new InternalTlsOptions();
    tls.Validate();
    TransportSecurity.Require("LoginTls (client-Login HTTPS)", tls.Enabled,
        configuration.GetValue<bool>(TransportSecurity.AllowPlaintextKey));

    var serverAddress = configuration["ServerAddress"] ?? throw new InvalidOperationException("ServerAddress is required.");
    if (tls.Enabled != (new Uri(serverAddress).Scheme == Uri.UriSchemeHttps))
    {
        throw new InvalidOperationException("LoginTls and ServerAddress scheme disagree.");
    }

    if (tls.Enabled)
    {
        var certificate = InternalTls.LoadCertificate(tls);
        builder.WebHost.ConfigureKestrel(kestrel => kestrel.ConfigureHttpsDefaults(https => https.ServerCertificate = certificate));
    }

    return serverAddress;
}

static void RequireSecrets(IConfiguration configuration)
{
    if (string.IsNullOrWhiteSpace(configuration["CharacterInfo:InternalKey"]))
    {
        throw new InvalidOperationException("CharacterInfo:InternalKey must be supplied by an environment variable.");
    }

    if (string.IsNullOrWhiteSpace(configuration["Security:TicketSigningKey"])
        || string.IsNullOrWhiteSpace(configuration["Security:OpsBusKey"]))
    {
        throw new InvalidOperationException("Security:TicketSigningKey and Security:OpsBusKey must be supplied by environment variables.");
    }
}

static void AddObservability(WebApplicationBuilder builder, ServerIdentityOptions identity)
{
    builder.AddGameServerLogging(identity.ServiceId);
    // 게임 지표는 없고 공통 지표(런타임·요청·서버 간 호출)만 낸다. /metrics는 서비스 포트에 함께 연다.
    builder.AddGameServerMetrics(identity.ServiceId);
    // DB 구간 span은 드라이버가 이미 만든다. 그 원본만 켠다(로컬에서 쓰는 Sqlite 드라이버에는 계측이 없다).
    builder.AddGameServerTracing(identity.ServiceId, ["MySqlConnector", "Npgsql"]);

    // 게임 루프가 없는 서버라 liveness는 "프로세스가 응답하는가"가 전부다.
    // readiness는 로그인이 실제로 쓰는 두 의존성만 본다. CharacterInfo는 이 서버보다 뒤에 뜨므로 여기서 기다리지 않는다.
    builder.Services.AddServiceDrain();
    builder.Services.AddHealthChecks()
        // 종료가 시작되면 readiness가 먼저 내려간다. 앞단은 이 신호로 새 요청을 다른 인스턴스로 보낸다.
        .AddDrainCheck()
        .AddServiceCheck<RedisStore>("redis", store => store.IsConnected, GameServerHealthChecks.ReadyTag)
        // 접속만이 아니라 계정 표가 있는지까지 본다. 마이그레이션 전의 빈 DB는 ready가 아니다.
        .AddServiceCheck<SchemaProbe>("database", (schema, token) => schema.TablesExistAsync("Account", ["Account"], token),
            GameServerHealthChecks.ReadyTag);
}

// Infrastructure: 포트 -> 구현체 연결
static void AddInfrastructure(IServiceCollection services, IConfiguration configuration)
{
    services.AddTransient<IAccountRepository, AccountRepository>();
    services.AddHttpClient(nameof(CharacterInfoClient), client =>
    {
        client.BaseAddress = new Uri(
            configuration["CharacterInfo:BaseUrl"] ?? throw new InvalidOperationException("CharacterInfo:BaseUrl is required."));
        client.Timeout = TimeSpan.FromSeconds(3);
    });
    services.AddSingleton<ICharacterInfoClient, CharacterInfoClient>();
    services.AddSingleton<IGmClient, GmClient>();

    // 운영 도구의 점검 상태·명령 방송도 같은 Redis를 쓴다. 연결은 프로세스에 하나만 둔다.
    services.AddSingleton<IConnectionMultiplexer>(_ => ConnectionMultiplexer.Connect(
        configuration["DbConfig:Redis"] ?? throw new InvalidOperationException("DbConfig:Redis is required.")));
    // 헬스체크가 Redis 연결 상태를 읽어야 해서 구현체로도 꺼낼 수 있게 둔다(MasterDataProvider와 같은 방식).
    services.AddSingleton<RedisStore>();
    services.AddSingleton<IRedisStore>(sp => sp.GetRequiredService<RedisStore>());

    // 점검 상태의 원본은 Account DB 이고 OpsRedisStore 는 Redis 를 사본으로 쓴다.
    services.AddTransient<MaintenanceStateRepository>();
    services.AddSingleton<IOpsStore, OpsRedisStore>();
    services.AddSingleton<OpsKeys>();
    services.AddTransient<IAccountSanctionRepository, AccountSanctionRepository>();
    services.AddTransient<IOpsAuditLog, OpsAuditRepository>();
    // 치팅 관찰 기록의 검토·제재 경로. 감사 로그와 같은 Log DB 를 본다.
    services.AddTransient<IAnomalyReview, AnomalyReviewRepository>();
    // 아이템 복구가 근거로 삼는 게임 로그 조회.
    services.AddTransient<IGameEventLookup, GameEventLookupRepository>();

    AddServiceDiscovery(services, configuration);

    services.AddSingleton<MasterDataProvider>();
    services.AddSingleton<IMasterDataProvider>(sp => sp.GetRequiredService<MasterDataProvider>());
}

static void AddServiceDiscovery(IServiceCollection services, IConfiguration configuration)
{
    // 채널 목록은 등록소가 준다. 로그인 서버는 Field 주소를 설정으로 알지 않는다.
    // 등록소는 게임 Redis 와 나눌 수 있고, 여러 대에 이중으로 쓸 수도 있다.
    services.AddSingleton(provider => SharedDiscovery.ServiceRegistryConnections.Create(
        configuration[SharedDiscovery.ServiceRegistryConnections.ConfigurationKey],
        provider.GetRequiredService<IConnectionMultiplexer>(),
        provider.GetRequiredService<ILoggerFactory>().CreateLogger("discovery")));
    services.AddSingleton<SharedDiscovery.ServiceRegistry>();
    services.AddSingleton<IWorldChannelProvider, LoginServer.Infrastructure.Discovery.WorldChannelProvider>();

    // 증설·축소 판단. 판단만 하고 실행은 하지 않는다 — 실행은 오케스트레이터의 몫이다.
    var scaling = configuration.GetSection(SharedDiscovery.ScalingPolicy.SectionName).Get<SharedDiscovery.ScalingPolicy>()
        ?? new SharedDiscovery.ScalingPolicy();
    scaling.Validate();
    services.AddSingleton(scaling);
    services.AddSingleton(TimeProvider.System);
    services.AddSingleton<LoginServer.Infrastructure.Discovery.ScalingWatcher>();
    services.AddHostedService(provider => provider.GetRequiredService<LoginServer.Infrastructure.Discovery.ScalingWatcher>());
}

// Application: 유스케이스 서비스
static void AddApplicationServices(IServiceCollection services)
{
    services.AddScoped<LoginService>();
    services.AddScoped<CreateAccountService>();
    services.AddScoped<CreateCharacterService>();
    services.AddScoped<CharacterListService>();
    services.AddScoped<DeleteCharacterService>();
    services.AddScoped<EnterFieldService>();
    services.AddScoped<WorldListService>();
    services.AddScoped<CharacterCreationDefaultsService>();
    services.AddScoped<ServiceGate>();
    services.AddScoped<OpsService>();
}

// 유입 제한. 계정 생성과 로그인은 인증 전 경로라 아무나 두드릴 수 있고,
// 로그인 한 번에 PBKDF2 60만 회가 돌기 때문에 그대로 두면 그 자체가 부하 통로가 된다.
// 나머지 경로는 인증 토큰이 필요하고 이미 계정 단위 잠금이 있어 더 느슨하게 잡는다.
//
// 한도를 설정으로 뺀 이유: 부하 클라이언트(tests/LoadClient)는 봇마다 계정을 새로 만들면서
// 전부 같은 IP에서 들어온다. 실제 클라이언트에는 없는 성질이라 기본값을 부하 시험에 맞추면
// 상용에서 의미 없는 값이 되고, 반대로 두면 부하 시험이 돌지 않는다. 그래서 로컬 실행 스크립트가
// 이 값을 올린다(tools/local/Start-Servers.ps1).
static void AddRateLimiting(IServiceCollection services, IConfiguration configuration)
{
    var authPermitPerMinute = configuration.GetValue("RateLimit:AuthPermitPerMinute", 30);
    var globalPermitPerMinute = configuration.GetValue("RateLimit:GlobalPermitPerMinute", 600);
    var queueStreamsPerIp = configuration.GetValue("RateLimit:QueueStreamsPerIp", 3);
    if (queueStreamsPerIp is < 1 or > 100)
    {
        throw new InvalidOperationException("RateLimit:QueueStreamsPerIp must be 1-100.");
    }

    services.AddRateLimiter(limiter =>
    {
        limiter.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
        limiter.AddPolicy(RateLimitPolicies.Auth, context => RateLimitPartition.GetFixedWindowLimiter(
            ClientKey(context),
            _ => new FixedWindowRateLimiterOptions { PermitLimit = authPermitPerMinute, Window = TimeSpan.FromMinutes(1) }));
        limiter.AddPolicy(RateLimitPolicies.QueueStream, context => RateLimitPartition.GetConcurrencyLimiter(
            ClientKey(context),
            _ => new ConcurrencyLimiterOptions { PermitLimit = queueStreamsPerIp, QueueLimit = 0 }));
        limiter.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(context =>
            RateLimitPartition.GetFixedWindowLimiter(ClientKey(context),
                _ => new FixedWindowRateLimiterOptions { PermitLimit = globalPermitPerMinute, Window = TimeSpan.FromMinutes(1) }));
    });
}

// 제한의 단위는 호출한 곳이다. 프록시 뒤에 두면 X-Forwarded-For를 신뢰하도록 바꿔야 한다.
static string ClientKey(HttpContext context) => context.Connection.RemoteIpAddress?.ToString() ?? "unknown";
