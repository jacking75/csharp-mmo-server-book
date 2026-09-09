using DBWorkerServer;
using Serilog;
using SharedObservability;
using SharedPersistence;
using SharedProtocol;

// 설정을 읽기 전에 터지는 시작 실패도 로그로 남긴다.
Log.Logger = new LoggerConfiguration().WriteTo.Console().CreateBootstrapLogger();

try
{
    var builder = WebApplication.CreateBuilder(args);
    builder.Services.AddRelationalPersistence(builder.Configuration);
    var options = builder.Configuration.GetSection("DBWorker").Get<DbWorkerOptions>() ?? new DbWorkerOptions();
    options.InternalKey = builder.Configuration["DBWorker:InternalKey"] ?? options.InternalKey;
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
    builder.Services.AddHealthChecks()
        .AddServiceCheck<IRelationalConnectionFactory>("database", async (connections, token) =>
        {
            await using var connection = await connections.OpenAsync("Game", token);
            return true;
        }, GameServerHealthChecks.ReadyTag);
    builder.Services.AddSingleton<DbWorkerMetrics>();
    builder.Services.AddSingleton(options);
    builder.Services.AddSingleton(identity);
    builder.Services.AddSingleton(new ServerInstance(identity));
    var databaseProvider = builder.Configuration[$"{RelationalDatabaseOptions.SectionName}:Provider"] ?? string.Empty;
    builder.Services.AddSingleton(new DbRequestLimiter(databaseProvider.Equals("Sqlite", StringComparison.OrdinalIgnoreCase) ? 8 : 64));
    builder.Services.AddScoped<CharacterRepository>();
    builder.Services.AddScoped<NpcRepository>();
    builder.Services.AddScoped<SkillRepository>();
    builder.Services.AddScoped<CombatRepository>();
    var app = builder.Build();

    app.UseGameServerRequestLogging("/internal/npcs/owner");
    app.MapGameServerMetrics();
    app.MapGameServerHealthChecks();

    var metrics = app.Services.GetRequiredService<DbWorkerMetrics>();
    app.Use(async (context, next) =>
    {
        if (!context.Request.Path.StartsWithSegments("/internal")
            || !HttpMethods.IsPost(context.Request.Method))
        {
            await next();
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

    // 키 비교는 상수 시간으로 한다. 어디까지 맞았는지가 응답 시간으로 새어 나가지 않게(S02).
    bool Authorized(HttpRequest request) => request.Headers.TryGetValue("X-Internal-Key", out var value)
        && InternalSecurity.KeyMatches(value, options.InternalKey);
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
    app.MapPost("/internal/npcs/owner", async (HttpRequest http, NpcLeaseRequest request, NpcRepository repository, CancellationToken token) => !Valid(http, request.WorldId) ? UnauthorizedOrWorld(http, request.WorldId) : Results.Ok(await repository.OwnerAsync(token)));
    app.MapPost("/internal/skills/list", async (HttpRequest http, SkillCatalogRequest request, SkillRepository repository, CancellationToken token) => !Valid(http, request.WorldId) ? UnauthorizedOrWorld(http, request.WorldId) : Results.Ok(await repository.ListAsync(token)));
    app.MapPost("/internal/npcs/spawns", async (HttpRequest http, NpcSpawnCatalogRequest request, NpcRepository repository, CancellationToken token) => !Valid(http, request.WorldId) ? UnauthorizedOrWorld(http, request.WorldId) : Results.Ok(await repository.SpawnsAsync(request, token)));
    app.MapPost("/internal/combat/catalog", async (HttpRequest http, CombatCatalogRequest request, CombatRepository repository, CancellationToken token) => !Valid(http, request.WorldId) ? UnauthorizedOrWorld(http, request.WorldId) : Results.Ok(await repository.CatalogAsync(token)));
    app.MapPost("/internal/combat/reward", async (HttpRequest http, CombatRewardRequest request, CombatRepository repository, CancellationToken token) => !Valid(http, request.WorldId) ? UnauthorizedOrWorld(http, request.WorldId) : Results.Ok(await repository.RewardAsync(request, token)));
    app.MapPost("/internal/items/discard", async (HttpRequest http, ItemDiscardRequest request, CombatRepository repository, CancellationToken token) => !Valid(http, request.WorldId) ? UnauthorizedOrWorld(http, request.WorldId) : Results.Ok(await repository.DiscardAsync(request, token)));
    app.Run();
}
catch (Exception exception)
{
    Log.Fatal(exception, "DB 워커 서버가 예기치 않게 종료되었습니다");
}
finally
{
    Log.CloseAndFlush();
}
