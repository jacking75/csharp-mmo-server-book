using DatabaseMigrator;
using DataPipeline;

using Microsoft.Extensions.Options;

using SharedPersistence;

// 기획 자료 파이프라인.
//
//   기획자가 CSV 를 고친다 -> 이 도구가 검사한다 -> DB 에 반영한다 -> 서버가 다음 기동에서 읽는다.
//
// 프로그래머가 다시 배포하지 않아도 밸런스가 바뀌는 구조다. 검사 단계가 핵심이다 —
// 잘못된 값을 그대로 넣으면 그 사실이 몇 시간 뒤 게임 안에서 이상한 동작으로만 드러난다.
//
// 예)
//   dotnet DataPipeline.dll --validate
//   dotnet DataPipeline.dll --import --provider Sqlite --data-directory .local-data/sqlite
//   dotnet DataPipeline.dll --import --provider MySql --connection-master "Server=..." --connection-world-1 "Server=..."
try
{
    var arguments = Parse(args);
    var repositoryRoot = RepositoryPaths.FindRoot();
    var dataDirectory = arguments.GetValueOrDefault("source") is { Length: > 0 } source
        ? source : Path.Combine(repositoryRoot, "data");

    var report = new ValidationReport();
    var data = GameDataSet.Load(dataDirectory, report);

    // 읽기 오류(파일·칸 형식)가 있으면 표가 비어 있으므로 참조 검증을 돌리지 않는다. 돌리면 같은 원인이 연쇄 오류로 번진다.
    // 읽기 오류를 고치면 다음 실행에서 참조·범위 검증이 돈다.
    if (!report.HasErrors)
    {
        data.Validate(report);
    }

    if (report.HasErrors)
    {
        report.Print();
        return 1;
    }

    Console.WriteLine($"검증 통과: 아이템 {data.Items.Count}, NPC 종류 {data.NpcTypes.Count}, 스킬 {data.Skills.Count}, "
        + $"퀘스트 {data.Quests.Count}, NPC 배치 {data.NpcSpawns.Count}");
    if (!arguments.ContainsKey("import"))
    {
        return 0;
    }

    var provider = Enum.Parse<DatabaseProvider>(Required(arguments, "provider"), ignoreCase: true);
    var worlds = data.Worlds.Select(world => world.WorldId).ToArray();
    var options = new RelationalDatabaseOptions
    {
        Provider = provider.ToString(),
        DataDirectory = arguments.GetValueOrDefault("data-directory"),
        Connections = BuildConnections(provider, arguments, worlds),
    };

    var dialect = CreateDialect(provider);
    var importer = new GameDataImporter(new RelationalConnectionFactory(Options.Create(options)), dialect);
    var summary = await importer.ImportAllAsync(data);

    Console.WriteLine($"Master 반영: {summary.MasterRows}행");
    foreach (var (worldId, rows) in summary.WorldRows)
    {
        Console.WriteLine($"World {worldId} 반영: {rows}행");
    }

    if (summary.RemovedRows > 0)
    {
        Console.WriteLine($"CSV 에서 없어진 드롭·NPC 배치 정리: {summary.RemovedRows}행");
    }

    return 0;
}
catch (Exception exception)
{
    Console.Error.WriteLine(exception.Message);
    return 1;
}

// Sqlite 는 파일 이름이 정해져 있고, 나머지는 접속 문자열을 인자로 받는다.
static Dictionary<string, string> BuildConnections(DatabaseProvider provider, Dictionary<string, string> arguments, int[] worlds)
{
    var connections = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    if (provider == DatabaseProvider.Sqlite)
    {
        if (string.IsNullOrWhiteSpace(arguments.GetValueOrDefault("data-directory")))
        {
            throw new InvalidOperationException("--data-directory 인자가 필요하다.");
        }

        connections["Master"] = "Data Source=master.db;Mode=ReadWrite;Foreign Keys=True;Pooling=False";
        foreach (var worldId in worlds)
        {
            connections[$"GameWorld{worldId}"] = $"Data Source=game-world-{worldId}.db;Mode=ReadWrite;Foreign Keys=True;Pooling=False";
        }

        return connections;
    }

    connections["Master"] = Required(arguments, "connection-master");
    foreach (var worldId in worlds)
    {
        connections[$"GameWorld{worldId}"] = Required(arguments, $"connection-world-{worldId}");
    }

    return connections;
}

static Dictionary<string, string> Parse(string[] args)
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
