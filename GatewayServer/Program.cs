using System;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

using Serilog;

using GatewayServer;
using GatewayServer.Handlers;
using GatewayServer.Networking;
using GatewayServer.Redis;
using GatewayServer.Field;
using SharedObservability;
using SharedProtocol;

// 설정을 읽기 전에 터지는 시작 실패도 로그로 남긴다.
Log.Logger = new LoggerConfiguration().WriteTo.Console().CreateBootstrapLogger();

try
{
    var builder = Host.CreateApplicationBuilder(args);
    var gateway = builder.Configuration.GetSection("Gateway").Get<GatewayOptions>() ?? new GatewayOptions();
    gateway.Validate();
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
            admin.Services.AddHealthChecks()
                .AddServiceCheck<RedisTokenStore>("redis", tokens => tokens.IsConnected, GameServerHealthChecks.ReadyTag)
                .AddServiceCheck<FieldGameConnectionManager>("field-links", fields => fields.AllLinksConnected,
                    GameServerHealthChecks.ReadyTag);
        },
        admin =>
        {
            admin.MapGameServerMetrics();
            admin.MapGameServerHealthChecks();
        });
    // 서버 간 링크의 TLS. 설정하지 않으면 예전처럼 평문으로 돈다(S02).
    var internalTls = builder.Configuration.GetSection("InternalTls").Get<InternalTlsOptions>() ?? new InternalTlsOptions();
    internalTls.Validate();
    if (internalTls.Enabled && string.IsNullOrWhiteSpace(internalTls.Thumbprint))
        throw new InvalidOperationException("InternalTls:Thumbprint is required when the Gateway connects over TLS.");
    builder.Services.AddSingleton(internalTls);
    builder.Services.AddSingleton<GatewayMetrics>();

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
    builder.Services.AddSingleton<FieldAdmissionHandler>();
    builder.Services.AddSingleton<FieldGameConnectionManager>();
    builder.Services.AddSingleton<MoveInputHandler>();
    builder.Services.AddSingleton<EquipmentHandler>();
    builder.Services.AddSingleton<CombatHandler>();
    builder.Services.AddSingleton<LeaveFieldHandler>();
    builder.Services.AddSingleton<LoginHandler>();
    builder.Services.AddSingleton<AuthTimeoutMonitor>();
    builder.Services.AddHostedService<GatewayNetworkServer>();
    builder.Services.AddHostedService(services => services.GetRequiredService<FieldGameConnectionManager>());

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
