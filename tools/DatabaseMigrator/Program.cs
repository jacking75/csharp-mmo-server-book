using DatabaseMigrator;

using Microsoft.Extensions.Options;

using SharedPersistence;

// 사용 예
//   dotnet DatabaseMigrator.dll --provider Sqlite --database account --connection "Data Source=account.db;Mode=ReadWrite"
//     --data-directory .local-data/sqlite --up
//   dotnet DatabaseMigrator.dll --provider MySql --database game --connection "Server=...;Database=game1" --status
//   dotnet DatabaseMigrator.dll --provider PostgreSql --database master --connection "Host=..." --down --to 3
//   dotnet DatabaseMigrator.dll --provider MySql --database game --connection "..." --up --allow-contract
//
// --allow-contract 는 축소 마이그레이션(열·표·색인을 지우거나 이름을 바꾸는 것)을 허락한다.
// 이미 돌고 있는 DB 에는 이 허락 없이 적용되지 않는다 — 옛 모양을 아직 쓰는 프로세스가 남아 있으면
// 그 순간 깨지기 때문이다. 절차는 docs/operations-runbook.md 7절.
try
{
    var arguments = ParseArguments(args);
    var provider = Enum.Parse<DatabaseProvider>(Required(arguments, "provider"), ignoreCase: true);
    var database = Required(arguments, "database");
    if (!MigrationCatalog.Databases.Contains(database))
    {
        throw new InvalidOperationException($"--database 는 {string.Join(", ", MigrationCatalog.Databases)} 중 하나여야 한다.");
    }

    var options = new RelationalDatabaseOptions
    {
        Provider = provider.ToString(),
        // 서버의 기본 문장 시한(10초)은 호출자 3초에 맞춘 것이다. 큰 표를 바꾸는 ALTER 는 그보다 오래 걸릴 수 있다.
        CommandTimeoutSeconds = 600,
        DataDirectory = arguments.GetValueOrDefault("data-directory"),
        Connections = { ["Target"] = Required(arguments, "connection") },
    };

    // 서버는 DB 파일을 만들지 않는다(RelationalDatabaseOptions가 ReadWriteCreate를 ReadWrite로 낮춘다).
    // 스키마의 주인인 이 도구만 없는 파일을 만든다. MySQL·PostgreSQL은 DB 생성이 운영자의 몫이라 여기서 하지 않는다.
    if (provider == DatabaseProvider.Sqlite)
    {
        EnsureSqliteFile(options);
    }

    var runner = new MigrationRunner(
        new RelationalConnectionFactory(Options.Create(options)), CreateDialect(provider), RepositoryPaths.FindRoot());

    if (arguments.ContainsKey("status"))
    {
        foreach (var status in await runner.StatusAsync("Target", database))
        {
            Console.WriteLine($"{(status.Applied ? "[x]" : "[ ]")} {status.Id}  [{status.Phase.ToString().ToLowerInvariant()}]"
                + (status.ChecksumChanged ? "  (내용이 바뀌었다)" : string.Empty)
                + (status.Reversible ? string.Empty : "  (되돌리기 없음)"));
        }

        return 0;
    }

    if (arguments.ContainsKey("down"))
    {
        var target = int.Parse(Required(arguments, "to"));
        var reverted = await runner.DownAsync("Target", database, target);
        Console.WriteLine(reverted.Count == 0
            ? $"{database}: 되돌릴 마이그레이션이 없다."
            : $"{database}: 되돌렸다 — {string.Join(", ", reverted)}");
        return 0;
    }

    // 축소는 옛 모양을 쓰는 프로세스가 모두 내려간 뒤에만 적용한다. 그 판단은 사람이 한다.
    var executed = await runner.UpAsync("Target", database, allowContract: arguments.ContainsKey("allow-contract"));
    Console.WriteLine(executed.Count == 0
        ? $"{database}: 이미 최신이다."
        : $"{database}: 적용했다 — {string.Join(", ", executed)}");
    return 0;
}
catch (Exception exception)
{
    Console.Error.WriteLine(exception.Message);
    return 1;
}

static void EnsureSqliteFile(RelationalDatabaseOptions options)
{
    var dataSource = new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder(options.Connections["Target"]).DataSource;
    if (string.IsNullOrWhiteSpace(dataSource) || dataSource == ":memory:")
    {
        return;
    }

    var directory = Path.GetFullPath(options.DataDirectory ?? ".");
    Directory.CreateDirectory(directory);

    var path = Path.IsPathRooted(dataSource) ? dataSource : Path.Combine(directory, dataSource);
    if (!File.Exists(path))
    {
        File.Create(path).Dispose();
    }
}

static Dictionary<string, string> ParseArguments(string[] args)
{
    var parsed = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    for (var index = 0; index < args.Length; index++)
    {
        if (!args[index].StartsWith("--", StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"알 수 없는 인자다: {args[index]}");
        }

        var name = args[index][2..];
        var hasValue = index + 1 < args.Length && !args[index + 1].StartsWith("--", StringComparison.Ordinal);
        parsed[name] = hasValue ? args[++index] : string.Empty;
    }

    return parsed;
}

static string Required(Dictionary<string, string> arguments, string name)
    => arguments.TryGetValue(name, out var value) && !string.IsNullOrWhiteSpace(value)
        ? value : throw new InvalidOperationException($"--{name} 인자가 필요하다.");

static IDatabaseDialect CreateDialect(DatabaseProvider provider) => provider switch
{
    DatabaseProvider.Sqlite => new SqliteDatabaseDialect(),
    DatabaseProvider.MySql => new MySqlDatabaseDialect(),
    DatabaseProvider.PostgreSql => new PostgreSqlDatabaseDialect(),
    _ => throw new InvalidOperationException("지원하지 않는 관계형 DB Provider다.")
};
