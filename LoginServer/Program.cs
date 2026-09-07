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
using SharedPersistence;
using SharedProtocol;

Log.Logger = new LoggerConfiguration()
    .MinimumLevel.Information()
    .Enrich.FromLogContext()
    .WriteTo.Console()
    .CreateLogger();

try
{
    var builder = WebApplication.CreateBuilder(args);
    var configuration = builder.Configuration;
    var identity = configuration.GetSection("ServiceIdentity").Get<ServerIdentityOptions>() ?? new ServerIdentityOptions();
    identity.Validate("login", false);
    if (string.IsNullOrWhiteSpace(configuration["CharacterInfo:InternalKey"]))
        throw new InvalidOperationException("CharacterInfo:InternalKey must be supplied by an environment variable.");

    builder.Host.UseSerilog();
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
    builder.Services.AddSingleton<IRedisStore, RedisStore>();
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

    app.UseMiddleware<CheckAuthenticatedUser>();
    app.UseRouting();
    app.MapControllers();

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
