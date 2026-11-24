using LoginServer.Infrastructure.Database;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using SharedPersistence;
using StackExchange.Redis;

/// <summary>
/// 세 Provider(SQLite·MySQL·PostgreSQL)에서 DB 계약을 검사한다. 주제별 검사는 같은 이름의 partial 파일에 나뉘어 있다.
/// </summary>
internal static partial class DatabaseContractVerification
{
    private static readonly string[] LogicalDatabases = ["Account", "Master", "Game1", "Game2", "Log"];

    // 논리 연결 이름 -> 마이그레이션 폴더. 월드 DB 두 벌은 같은 game 사다리를 쓴다.
    private static readonly Dictionary<string, string> MigrationDatabases = new()
    {
        ["Account"] = "account",
        ["Master"] = "master",
        ["Game1"] = "game",
        ["Game2"] = "game",
        ["Log"] = "log",
    };

    private static int _passedAssertions;

    public static async Task RunAsync(string providerName, bool includeRedis = true)
    {
        var provider = ParseProvider(providerName);
        var temporaryDirectory = Path.Combine(Path.GetTempPath(), $"db03-{provider}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(temporaryDirectory);

        try
        {
            var options = CreateOptions(provider, temporaryDirectory);
            await VerifyInvalidConfigurationAsync(provider, temporaryDirectory);
            await InitializeSchemasAsync(options);
            await SeedAsync(options);
            await VerifyContractsAsync(options, includeRedis);

            if (_passedAssertions == 0)
            {
                throw new InvalidOperationException("DB03 contract checks ran no assertions.");
            }

            var scope = includeRedis ? "all" : "all except Redis";
            Console.WriteLine($"DB03 {scope} contract checks passed for {provider}. Assertions={_passedAssertions}");
        }
        finally
        {
            if (Directory.Exists(temporaryDirectory))
            {
                Directory.Delete(temporaryDirectory, true);
            }
        }
    }

    private static DatabaseProvider ParseProvider(string providerName) => providerName.ToLowerInvariant() switch
    {
        "sqlite" => DatabaseProvider.Sqlite,
        "mysql" => DatabaseProvider.MySql,
        "postgresql" => DatabaseProvider.PostgreSql,
        _ => throw new InvalidOperationException($"Unsupported --provider value: {providerName}")
    };

    private static RelationalDatabaseOptions CreateOptions(DatabaseProvider provider, string dataDirectory)
    {
        if (provider == DatabaseProvider.Sqlite)
        {
            var connections = LogicalDatabases.ToDictionary(
                name => name,
                name => $"Data Source={name.ToLowerInvariant()}.db;Mode=ReadWrite;Foreign Keys=True;Pooling=False",
                StringComparer.OrdinalIgnoreCase);
            foreach (var name in LogicalDatabases)
            {
                File.WriteAllBytes(Path.Combine(dataDirectory, $"{name.ToLowerInvariant()}.db"), []);
            }

            return new RelationalDatabaseOptions
            {
                Provider = "Sqlite",
                DataDirectory = dataDirectory,
                Connections = connections
            };
        }

        var prefix = provider == DatabaseProvider.MySql ? "MYSQL" : "POSTGRESQL";
        var externalConnections = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var logicalName in LogicalDatabases)
        {
            var environmentName = $"MMORPG_DB03_{prefix}_{logicalName.ToUpperInvariant()}";
            externalConnections[logicalName] = Environment.GetEnvironmentVariable(environmentName)
                ?? throw new InvalidOperationException($"DB03 connection environment variable is missing: {environmentName}");
        }

        return new RelationalDatabaseOptions
        {
            Provider = provider == DatabaseProvider.MySql ? "MySql" : "PostgreSql",
            Connections = externalConnections
        };
    }

    private static async Task VerifyInvalidConfigurationAsync(DatabaseProvider provider, string dataDirectory)
    {
        var unknownRejected = false;
        try
        {
            _ = new RelationalConnectionFactory(Options.Create(new RelationalDatabaseOptions { Provider = "Unknown" }));
        }
        catch (InvalidOperationException)
        {
            unknownRejected = true;
        }

        Require(unknownRejected, "provider config: unknown provider was accepted.");

        var missing = new RelationalDatabaseOptions { Provider = provider.ToString() };
        var missingRejected = false;
        try
        {
            _ = missing.GetConnectionString("Account");
        }
        catch (InvalidOperationException)
        {
            missingRejected = true;
        }

        Require(missingRejected, "provider config: missing connection was accepted.");

        var sqliteOutside = new RelationalDatabaseOptions
        {
            Provider = "Sqlite",
            DataDirectory = dataDirectory,
            Connections = new Dictionary<string, string> { ["Probe"] = "Data Source=../outside.db" }
        };
        var outsideRejected = false;
        try
        {
            _ = sqliteOutside.GetConnectionString("Probe");
        }
        catch (InvalidOperationException)
        {
            outsideRejected = true;
        }

        Require(outsideRejected, "provider config: SQLite path escape was accepted.");
        await Task.CompletedTask;
    }

    private static async Task VerifyContractsAsync(RelationalDatabaseOptions options, bool includeRedis)
    {
        var provider = options.GetProvider();
        var dialect = CreateDialect(provider);
        var factory = new RelationalConnectionFactory(Options.Create(options));
        var accountRepository = new AccountRepository(factory, dialect, NullLogger<AccountRepository>.Instance);
        var accountId = await VerifyParallelAccountCreationAsync(accountRepository);

        var firstWorld = CreateCharacterRepository(options, dialect, "Game1", 1);
        var secondWorld = CreateCharacterRepository(options, dialect, "Game2", 2);
        var first = await VerifyWorldIsolationAsync(firstWorld, secondWorld, accountId);
        await VerifyCharacterIdentityAsync(firstWorld, accountId);
        await VerifyNicknameContractsAsync(firstWorld, accountId);

        await VerifyRollbackAndConstraintsAsync(factory, dialect);
        await VerifyWriterAndReplayAsync(firstWorld, factory, dialect, first);
        await VerifyNpcContractAsync(options, dialect, factory);
        await VerifyContentContractsAsync(options, dialect, factory, accountId + 300);
        await VerifyHairStylesAsync(firstWorld, accountId + 500);
        await VerifyExpansionContractsAsync(options, dialect, factory, accountId + 700);
        await VerifyDatabaseFailureClassificationAsync(options, dialect, factory, accountId + 200);
        await VerifyReapplyPreservesDataAsync(options, factory, dialect);

        if (!includeRedis)
        {
            return;
        }

        await VerifyRedisAvailableAsync(provider);
    }

    private static async Task VerifyRedisAvailableAsync(DatabaseProvider provider)
    {
        using var redis = await ConnectionMultiplexer.ConnectAsync($"{LocalRedis.Endpoint},abortConnect=false,connectTimeout=2000");
        var redisKey = $"db03:{provider}:{Guid.NewGuid():N}";
        var redisDatabase = redis.GetDatabase();
        await redisDatabase.StringSetAsync(redisKey, "ok", TimeSpan.FromSeconds(30));
        Require(await redisDatabase.StringGetAsync(redisKey) == "ok", "redis: Redis remained unavailable with relational provider.");
        await redisDatabase.KeyDeleteAsync(redisKey);
    }

    private static void Require(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }

        _passedAssertions++;
    }
}
