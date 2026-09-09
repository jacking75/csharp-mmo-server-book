using NPCServer;
using NPCServer.Infrastructure;
using NPCServer.Simulation;
using Serilog;
using SharedObservability;
using SharedProtocol;

// 설정을 읽기 전에 터지는 시작 실패도 로그로 남긴다.
Log.Logger = new LoggerConfiguration().WriteTo.Console().CreateBootstrapLogger();

try
{
    var builder = WebApplication.CreateBuilder(args);
    var options = builder.Configuration.GetSection("NPC").Get<NpcOptions>() ?? new();
    options.InternalKey = builder.Configuration["NPC:InternalKey"] ?? options.InternalKey;
    options.Validate();
    var identity = builder.Configuration.GetSection("ServiceIdentity").Get<ServerIdentityOptions>() ?? new ServerIdentityOptions();
    identity.Validate("npc", true);
    if (identity.WorldId != options.WorldId)
        throw new InvalidOperationException("NPC ServiceIdentity world does not match NPC world.");

    builder.AddGameServerLogging(identity.ServiceId);
    // /metrics는 서비스 포트(Urls)에 함께 연다. 프로세스마다 이미 고유한 포트라 충돌이 없다.
    builder.AddGameServerMetrics(identity.ServiceId, NpcMetrics.MeterName);
    // 200ms 주기로 밀어 넣는 스냅샷은 요청-응답이 아니다. 추적 표본에서 뺀다.
    builder.AddGameServerTracing(identity.ServiceId, [], "/internal/npcs/snapshot");
    // F02가 만든 lease 상태가 그대로 readiness다. Standby(다른 인스턴스가 lease를 쥠)나 Faulted면 이 인스턴스는 일하지 않는다.
    // liveness는 lease를 보지 않는다 — 대기 중인 정상 프로세스를 죽이지 않기 위해서다.
    builder.Services.AddHealthChecks()
        .AddServiceCheck<NpcLoop>("npc-lease", loop => loop.Status == NpcLoopStatus.Running, GameServerHealthChecks.ReadyTag);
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
    builder.Services.AddHttpClient("fields", client => client.Timeout = TimeSpan.FromMilliseconds(500));
    builder.Services.AddSingleton<NpcCombatQueue>();
    builder.Services.AddSingleton<NpcLoop>();
    builder.Services.AddHostedService(services => services.GetRequiredService<NpcLoop>());

    var app = builder.Build();
    app.UseGameServerRequestLogging();
    app.MapGameServerMetrics();
    app.MapGameServerHealthChecks();
    app.MapPost("/internal/npcs/damage", async (HttpRequest request, NpcDamageRequest damage, NpcCombatQueue queue, CancellationToken token) =>
    {
        if (!request.Headers.TryGetValue("X-Npc-Key", out var key) || !string.Equals(key, options.InternalKey, StringComparison.Ordinal)) return Results.Unauthorized();
        if (damage.WorldId != options.WorldId || damage.NpcId <= 0 || damage.Damage <= 0) return Results.BadRequest();
        var result = await queue.EnqueueAsync(damage).WaitAsync(TimeSpan.FromSeconds(3), token);
        return Results.Ok(result);
    });
    app.Run();
}
catch (Exception exception)
{
    Log.Fatal(exception, "NPC 서버가 예기치 않게 종료되었습니다");
}
finally
{
    Log.CloseAndFlush();
}
