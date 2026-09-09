using System;
using LoginServer.Api.Middleware;
using LoginServer.Application.Ports;
using LoginServer.Application.Services;
using LoginServer.Infrastructure.Database;
using LoginServer.Infrastructure.CharacterInfo;
using LoginServer.Infrastructure.MasterData;
using LoginServer.Infrastructure.Redis;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Serilog;
using SharedObservability;
using SharedPersistence;
using SharedProtocol;

// 설정을 읽기 전에 터지는 시작 실패도 로그로 남긴다.
Log.Logger = new LoggerConfiguration().WriteTo.Console().CreateBootstrapLogger();

try
{
    var builder = WebApplication.CreateBuilder(args);
    var configuration = builder.Configuration;
    var identity = configuration.GetSection("ServiceIdentity").Get<ServerIdentityOptions>() ?? new ServerIdentityOptions();
    identity.Validate("login", false);
    if (string.IsNullOrWhiteSpace(configuration["CharacterInfo:InternalKey"]))
        throw new InvalidOperationException("CharacterInfo:InternalKey must be supplied by an environment variable.");

    builder.AddGameServerLogging(identity.ServiceId);
    // 게임 지표는 없고 공통 지표(런타임·요청·서버 간 호출)만 낸다. /metrics는 서비스 포트에 함께 연다.
    builder.AddGameServerMetrics(identity.ServiceId);
    // DB 구간 span은 드라이버가 이미 만든다. 그 원본만 켠다(로컬에서 쓰는 Sqlite 드라이버에는 계측이 없다).
    builder.AddGameServerTracing(identity.ServiceId, ["MySqlConnector", "Npgsql"]);
    // 게임 루프가 없는 서버라 liveness는 "프로세스가 응답하는가"가 전부다.
    // readiness는 로그인이 실제로 쓰는 두 의존성만 본다. CharacterInfo는 이 서버보다 뒤에 뜨므로 여기서 기다리지 않는다.
    builder.Services.AddHealthChecks()
        .AddServiceCheck<RedisStore>("redis", store => store.IsConnected, GameServerHealthChecks.ReadyTag)
        .AddServiceCheck<IRelationalConnectionFactory>("database", async (connections, token) =>
        {
            await using var connection = await connections.OpenAsync("Account", token);
            return true;
        }, GameServerHealthChecks.ReadyTag);
    builder.Services.AddSingleton(identity);
    builder.Services.AddSingleton(new ServerInstance(identity));

    builder.Services.Configure<DbConfig>(configuration.GetSection(nameof(DbConfig)));
    builder.Services.AddRelationalPersistence(configuration);

    // Infrastructure: 포트 -> 구현체 연결
    builder.Services.AddTransient<IAccountRepository, AccountRepository>();
    builder.Services.AddHttpClient(nameof(CharacterInfoClient), client =>
    {
        client.BaseAddress = new Uri(configuration["CharacterInfo:BaseUrl"] ?? throw new InvalidOperationException("CharacterInfo:BaseUrl is required."));
        client.Timeout = TimeSpan.FromSeconds(3);
    });
    builder.Services.AddSingleton<ICharacterInfoClient, CharacterInfoClient>();
    // 헬스체크가 Redis 연결 상태를 읽어야 해서 구현체로도 꺼낼 수 있게 둔다(MasterDataProvider와 같은 방식).
    builder.Services.AddSingleton<RedisStore>();
    builder.Services.AddSingleton<IRedisStore>(sp => sp.GetRequiredService<RedisStore>());
    builder.Services.AddSingleton<MasterDataProvider>();
    builder.Services.AddSingleton<IMasterDataProvider>(sp => sp.GetRequiredService<MasterDataProvider>());

    // Application: 유스케이스 서비스
    builder.Services.AddScoped<LoginService>();
    builder.Services.AddScoped<CreateAccountService>();
    builder.Services.AddScoped<CreateCharacterService>();
    builder.Services.AddScoped<CharacterListService>();
    builder.Services.AddScoped<DeleteCharacterService>();
    builder.Services.AddScoped<EnterFieldService>();
    builder.Services.AddScoped<WorldListService>();
    builder.Services.AddScoped<CharacterCreationDefaultsService>();

    builder.Services.AddControllers();

    var app = builder.Build();

    app.UseGameServerRequestLogging();
    app.UseMiddleware<CheckAuthenticatedUser>();
    app.UseRouting();
    app.MapControllers();
    app.MapGameServerMetrics();
    app.MapGameServerHealthChecks();

    // 시작 시 마스터 데이터 적재
    app.Services.GetRequiredService<MasterDataProvider>().Init();

    app.Run(configuration["ServerAddress"]);
}
catch (Exception ex)
{
    Log.Fatal(ex, "server terminated unexpectedly");
}
finally
{
    Log.CloseAndFlush();
}
