using System;
using System.Threading.Tasks;

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;

using Serilog;

using GatewayServer;
using GatewayServer.Handlers;
using GatewayServer.Networking;
using GatewayServer.Redis;
using GatewayServer.Field;
using SharedDiscovery;
using SharedObservability;
using SharedProtocol;
using StackExchange.Redis;

// 설정을 읽기 전에 터지는 시작 실패도 로그로 남긴다.
Log.Logger = new LoggerConfiguration().WriteTo.Console().CreateBootstrapLogger();

try
{
    var builder = Host.CreateApplicationBuilder(args);
    var gateway = builder.Configuration.GetSection("Gateway").Get<GatewayOptions>() ?? new GatewayOptions();
    gateway.Validate();
    // 이 Gateway 를 부르는 쪽과 그 키(P02). 게임 트래픽은 클라이언트가 들고 오므로, 내부 호출은 종료 명령 하나뿐이다.
    var operatorKeys = InternalKeyRing.FromPairs(builder.Configuration.GetSection("Gateway:InternalKeys").GetChildren()
        .Select(child => new KeyValuePair<string, string>(child.Key, child.Value ?? string.Empty)))
        .RequireCallers("Gateway:InternalKeys", InternalSecurity.OperatorRole);
    var identity = builder.Configuration.GetSection("ServiceIdentity").Get<ServerIdentityOptions>() ?? new ServerIdentityOptions();
    identity.Validate("gateway", true);
    if (identity.WorldId != gateway.WorldId)
        throw new InvalidOperationException("Gateway ServiceIdentity world does not match Gateway world.");

    builder.AddGameServerLogging(identity.ServiceId);
    // 추적기는 리스너가 아니라 Gateway 본체에 붙는다. span을 만드는 자리가 TCP 패킷 처리 스레드이기 때문이다.
    builder.AddGameServerTracing(identity.ServiceId, [GatewayTracing.ActivitySourceName]);
    // Gateway는 웹 호스트가 아니므로 /metrics와 /health를 열려면 최소 HTTP 리스너가 따로 필요하다.
    // 수집기도 그 리스너의 DI에 담아야 MapGameServerMetrics가 같은 MeterProvider를 읽는다.
    builder.AddAdminEndpoints(gateway.AdminPort,
        (host, admin) =>
        {
            admin.AddGameServerMetrics(identity.ServiceId, GatewayMetrics.MeterName);
            // 판정 대상은 Gateway 본체의 싱글턴이다. 리스너 DI에는 그 인스턴스를 그대로 담는다.
            admin.Services.AddSingleton(host.GetRequiredService<RedisTokenStore>());
            admin.Services.AddSingleton(host.GetRequiredService<FieldGameConnectionManager>());
            // 게임 루프가 없는 서버라 liveness는 "프로세스가 응답하는가"가 전부다. readiness만 의존성을 본다.
            // 종료 상태와 수명주기는 바깥 호스트의 것을 그대로 본다. 리스너에 새로 만들면 종료를 알아차리지 못한다.
            admin.Services.AddSingleton(host.GetRequiredService<ServiceDrainState>());
            admin.Services.AddSingleton(new HostLifetime(host.GetRequiredService<IHostApplicationLifetime>()));
            admin.Services.AddHealthChecks()
                .AddServiceCheck<RedisTokenStore>("redis", tokens => tokens.IsConnected, GameServerHealthChecks.ReadyTag)
                .AddServiceCheck<FieldGameConnectionManager>("field-links", fields => fields.AllLinksConnected,
                    GameServerHealthChecks.ReadyTag)
                // 종료가 시작되면 readiness가 먼저 내려간다(O01).
                .AddDrainCheck();
        },
        admin =>
        {
            admin.MapGameServerMetrics();
            admin.MapGameServerHealthChecks();
            // 정상 종료를 밖에서 시작시키는 자리(O01). 이 리스너는 루프백에만 열리고, 내부 키도 요구한다.
            admin.MapPost(ServiceDrainExtensions.ShutdownPath, (Microsoft.AspNetCore.Http.HttpRequest request, HostLifetime host) =>
            {
                // 종료를 시작시키는 것은 배포 도구다(P02). Gateway 를 부르는 유일한 쌍이라 꾸러미도 하나다.
                if (!operatorKeys.Matches(request.Headers[InternalSecurity.CallerHeader], request.Headers[InternalSecurity.KeyHeader]))
                    return Microsoft.AspNetCore.Http.Results.Unauthorized();
                _ = Task.Run(async () => { await Task.Delay(100); host.Lifetime.StopApplication(); });
                return Microsoft.AspNetCore.Http.Results.Ok(new { result = 0 });
            });
        });
    // 서버 간 링크의 TLS. 설정하지 않으면 예전처럼 평문으로 돈다(S02).
    var internalTls = builder.Configuration.GetSection("InternalTls").Get<InternalTlsOptions>() ?? new InternalTlsOptions();
    internalTls.Validate();
    if (internalTls.Enabled && string.IsNullOrWhiteSpace(internalTls.Thumbprint))
        throw new InvalidOperationException("InternalTls:Thumbprint is required when the Gateway connects over TLS.");
    builder.Services.AddSingleton(internalTls);
    // 클라이언트 구간 암호화(P01). 인증서를 주지 않으면 예전처럼 평문으로 돈다 —
    // 앞단 프록시에서 종단하는 배치를 위한 것이고, 그 경우 이 Gateway 는 프록시 뒤에만 있어야 한다.
    var clientLink = builder.Configuration.GetSection(ClientLinkSecurityOptions.SectionName).Get<ClientLinkSecurityOptions>() ?? new ClientLinkSecurityOptions();
    clientLink.Validate();
    builder.Services.AddSingleton(clientLink);
    builder.Services.AddSingleton<ClientLinkHandshake>();
    builder.Services.AddServiceDrain();
    // 접속자마다 Field 반납 왕복이 필요하다. 기본 종료 시한(5초)으로는 모자란다.
    builder.Services.Configure<HostOptions>(host => host.ShutdownTimeout = TimeSpan.FromSeconds(30));
    builder.Services.AddSingleton<GatewayMetrics>();
    // Redis 연결은 프로세스에 하나만 둔다. 토큰 저장소(S03)·운영 명령 구독(O05)·등록소(X02)가 같이 쓴다.
    // DBWorker 주소를 여기서 먼저 확정해야 아래 게임 로그 클라이언트가 옛 주소를 물고 가지 않는다.
    var redis = ConnectionMultiplexer.Connect(gateway.Redis);
    builder.Services.AddSingleton<IConnectionMultiplexer>(redis);
    using (var startupLoggers = LoggerFactory.Create(logging => logging.AddSerilog()))
    {
        // 등록소는 게임 Redis 와 나눌 수 있고, 여러 대에 이중으로 쓸 수도 있다(P04).
        var registryConnections = ServiceRegistryConnections.Create(
            builder.Configuration[ServiceRegistryConnections.ConfigurationKey], redis, startupLoggers.CreateLogger("discovery"));
        builder.Services.AddSingleton(registryConnections);
        gateway.DbWorkerUrl = ServiceDiscoveryExtensions.ResolveAtStartup(registryConnections, startupLoggers, gateway.WorldId, "db-worker", gateway.DbWorkerUrl);
    }
    // 접속·종료를 BI 로그로 남긴다(O06). 게임 루프가 아니라 배경 루프가 1초마다 묶어 보낸다.
    builder.Services.AddSingleton(new GameLogOptions { DbWorkerUrl = gateway.DbWorkerUrl, InternalKey = gateway.DbWorkerInternalKey, CallerRole = "gateway", WorldId = gateway.WorldId });
    builder.Services.AddHttpClient(nameof(GameLogClient), client =>
    {
        client.BaseAddress = new Uri(gateway.DbWorkerUrl);
        client.Timeout = TimeSpan.FromSeconds(3);
    });
    builder.Services.AddSingleton(services => new GameLogClient(
        services.GetRequiredService<IHttpClientFactory>().CreateClient(nameof(GameLogClient)),
        services.GetRequiredService<GameLogOptions>(),
        services.GetRequiredService<ILogger<GameLogClient>>()));

    builder.Services.Configure<GatewayOptions>(builder.Configuration.GetSection("Gateway"));
    builder.Services.AddSingleton(gateway);
    builder.Services.AddSingleton(identity);
    builder.Services.AddSingleton(new ServerInstance(identity));
    builder.Services.AddSingleton(TimeProvider.System);

    builder.Services.AddSingleton<ClientConnectionRegistry>();
    builder.Services.AddSingleton<UserManager>();
    builder.Services.AddSingleton<RedisTokenStore>();
    builder.Services.AddSingleton<RedisProcessor>();
    builder.Services.AddSingleton<SessionRateLimiter>();
    builder.Services.AddSingleton<PacketDispatcher>();
    builder.Services.AddSingleton<FieldAdmissionProcessor>();
    builder.Services.AddSingleton<FieldRouteTable>();
    // Field 목록은 설정이 아니라 등록소에서 온다(X02).
    builder.Services.AddSingleton<ServiceRegistry>();
    builder.Services.AddHostedService<FieldRouteDiscovery>();
    // 인스턴스 맵의 자리 배정(X01). FieldAdmissionProcessor 보다 먼저 필요하지만 DI 가 순서를 알아서 푼다.
    builder.Services.AddSingleton<InstanceStore>();
    // 종료할 때 입장을 다른 Gateway 에게 넘기는 자리(P03).
    builder.Services.AddSingleton<HandoverStore>();
    builder.Services.AddSingleton<FieldAdmissionHandler>();
    builder.Services.AddSingleton<FieldGameConnectionManager>();
    builder.Services.AddSingleton<MoveInputHandler>();
    builder.Services.AddSingleton<EquipmentHandler>();
    builder.Services.AddSingleton<FieldRequestHandler>();
    builder.Services.AddSingleton<LeaveFieldHandler>();
    builder.Services.AddSingleton<LoginHandler>();
    builder.Services.AddSingleton<ChatHandler>();
    builder.Services.AddSingleton<PartyStore>();
    builder.Services.AddSingleton<PartyHandler>();
    // 친구·길드(C03)와 랭킹(C06)은 소유 상태를 건드리지 않아 Gateway가 DBWorker에 바로 묻는다.
    builder.Services.AddHttpClient(nameof(SocialHandler), client =>
    {
        client.BaseAddress = new Uri(gateway.DbWorkerUrl);
        client.Timeout = TimeSpan.FromSeconds(3);
    });
    builder.Services.AddSingleton(services => new SocialHandler(
        services.GetRequiredService<IHttpClientFactory>().CreateClient(nameof(SocialHandler)),
        services.GetRequiredService<IConnectionMultiplexer>(),
        gateway,
        services.GetRequiredService<UserManager>(),
        services.GetRequiredService<ClientConnectionRegistry>(),
        services.GetRequiredService<ILogger<SocialHandler>>()));
    builder.Services.AddSingleton<AuthTimeoutMonitor>();
    builder.Services.AddSingleton<GatewayDrainService>();
    builder.Services.AddHostedService<GatewayNetworkServer>();
    builder.Services.AddHostedService(services => services.GetRequiredService<FieldGameConnectionManager>());
    builder.Services.AddHostedService<OpsSubscriber>();
    builder.Services.AddHostedService<ChatSubscriber>();
    builder.Services.AddHostedService<PartySubscriber>();
    builder.Services.AddHostedService(services => services.GetRequiredService<GameLogClient>());
    // 마지막에 등록해야 가장 먼저 멈춘다 — 네트워크와 작업 스레드가 아직 살아 있을 때 반납해야 하기 때문이다(O01).
    builder.Services.AddServiceDrainHandler(host => host.GetRequiredService<GatewayDrainService>().DrainAsync);

    builder.Build().Run();
}
catch (Exception ex)
{
    Log.Fatal(ex, "게이트웨이 서버가 예기치 않게 종료되었습니다");
}
finally
{
    Log.CloseAndFlush();
}
