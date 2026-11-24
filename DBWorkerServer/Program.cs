using DBWorkerServer;
using Serilog;
using SharedDiscovery;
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
    options.AcceptedKeys = InternalKeyRing.FromPairs(builder.Configuration.GetSection("DBWorker:InternalKeys").GetChildren()
        .Select(child => new KeyValuePair<string, string>(child.Key, child.Value ?? string.Empty)));
    options.Validate();

    var identity = builder.Configuration.GetSection("ServiceIdentity").Get<ServerIdentityOptions>() ?? new ServerIdentityOptions();
    identity.Validate("db-worker", true);
    if (identity.WorldId != options.WorldId)
    {
        throw new InvalidOperationException("DBWorker ServiceIdentity world does not match DBWorker world.");
    }

    builder.AddDbWorkerServices(options, identity);
    var app = builder.Build();

    app.UseGameServerRequestLogging("/internal/npcs/owner");
    app.MapGameServerMetrics();
    app.MapGameServerHealthChecks();
    app.MapServiceShutdown(options.AcceptedKeys);

    await app.VerifyWriteIsolationAsync();

    app.UseInternalRequestGate(options);
    app.MapDbWorkerEndpoints(options);
    app.Run();
}
catch (Exception exception)
{
    Log.Fatal(exception, "DBWorker server terminated unexpectedly");
}
finally
{
    Log.CloseAndFlush();
}
