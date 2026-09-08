using System;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

using Serilog;
using Serilog.Events;

using GatewayServer;
using GatewayServer.Handlers;
using GatewayServer.Networking;
using GatewayServer.Redis;
using GatewayServer.Field;
using SharedProtocol;

Log.Logger = new LoggerConfiguration()
    .MinimumLevel.Information()
    .MinimumLevel.Override("Microsoft", LogEventLevel.Warning)
    .Enrich.FromLogContext()
    // 동기 콘솔 싱크는 부하 시 모든 처리 스레드를 잠금 앞에 줄 세운다. 배경 스레드가 대신 쓴다.
    .WriteTo.Async(sink => sink.Console())
    .WriteTo.Async(sink => sink.File(
        "logs/gateway-.log",
        rollingInterval: RollingInterval.Day,
        retainedFileCountLimit: 14))
    .CreateLogger();

try
{
    var builder = Host.CreateApplicationBuilder(args);
    var gateway = builder.Configuration.GetSection("Gateway").Get<GatewayOptions>() ?? new GatewayOptions();
    gateway.Validate();
    var identity = builder.Configuration.GetSection("ServiceIdentity").Get<ServerIdentityOptions>() ?? new ServerIdentityOptions();
    identity.Validate("gateway", true);
    if (identity.WorldId != gateway.WorldId)
        throw new InvalidOperationException("Gateway ServiceIdentity world does not match Gateway world.");

    builder.Services.Configure<GatewayOptions>(builder.Configuration.GetSection("Gateway"));
    builder.Services.AddSingleton(gateway);
    builder.Services.AddSingleton(identity);
    builder.Services.AddSingleton(new ServerInstance(identity));

    builder.Logging.ClearProviders();
    builder.Services.AddSerilog();

    builder.Services.AddSingleton<ClientConnectionRegistry>();
    builder.Services.AddSingleton<UserManager>();
    builder.Services.AddSingleton<RedisTokenStore>();
    builder.Services.AddSingleton<RedisProcessor>();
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
