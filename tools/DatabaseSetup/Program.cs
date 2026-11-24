using System.Data.Common;
using DatabaseMigrator;
using DataPipeline;
using Microsoft.Extensions.Options;
using SharedPersistence;

// 개발용 SQLite DB를 처음부터 만든다.
//   1) 마이그레이션으로 스키마를 올리고
//   2) 기획 자료 파이프라인으로 내용을 채운다.
// 예전에는 두 번째가 이 파일 안의 시딩 코드였다. 지금은 data/*.csv 가 유일한 원본이고
// 이 도구는 그 파이프라인을 SQLite 개발 DB에 대해 한 번 돌릴 뿐이다.
if (!TryReadArguments(args, out var dataDirectory, out var error))
{
    Console.Error.WriteLine(error);
    Environment.ExitCode = 1;
    return;
}

var repositoryRoot = RepositoryPaths.FindRoot();
var options = CreateOptions(dataDirectory);
var connections = new RelationalConnectionFactory(Options.Create(options));
var dialect = new SqliteDatabaseDialect();
var migrations = new MigrationRunner(connections, dialect, repositoryRoot);

// 스키마는 마이그레이션이 유일한 원본이다. 새 파일이든 이미 쓰던 파일이든 같은 사다리를 올라간다.
foreach (var (connectionName, database, _) in DevelopmentDatabaseMap.All)
{
    await PrepareSqliteAsync(connections, connectionName);

    // 개발용 DB 를 처음부터 만드는 도구다. 옛 모양을 쓰는 프로세스가 없으므로 축소도 그대로 올린다.
    // 상용 경로는 tools/deploy/Invoke-Migrations.ps1 이고, 그쪽은 축소에 명시적인 허락을 요구한다.
    var executed = await migrations.UpAsync(connectionName, database, allowContract: true);
    Console.WriteLine(executed.Count == 0
        ? $"{connectionName}: 스키마가 이미 최신이다."
        : $"{connectionName}: 마이그레이션 적용 — {string.Join(", ", executed)}");
}

var report = new ValidationReport();
var content = GameDataSet.Load(Path.Combine(repositoryRoot, "data"), report);
content.Validate(report);
if (report.HasErrors)
{
    report.Print();
    Environment.ExitCode = 1;
    return;
}

var importer = new GameDataImporter(connections, dialect);
Console.WriteLine($"Master 반영: {await importer.ImportMasterAsync(content)}행");
foreach (var world in content.Worlds)
{
    var imported = await importer.ImportWorldAsync(content, $"GameWorld{world.WorldId}", world.WorldId);
    Console.WriteLine($"World {world.WorldId} 반영: {imported}행");
}

Console.WriteLine($"SQLite development databases initialized: {Path.GetFullPath(dataDirectory)}");

static bool TryReadArguments(string[] arguments, out string dataDirectory, out string error)
{
    dataDirectory = Path.Combine(RepositoryPaths.FindRoot(), ".local-data", "sqlite");
    error = "사용법: --provider Sqlite --initialize-development [--data-directory <경로>]";
    var providerIndex = Array.IndexOf(arguments, "--provider");

    if (arguments.Length < 3
        || !arguments.Contains("--initialize-development")
        || providerIndex < 0
        || providerIndex == arguments.Length - 1
        || !string.Equals(arguments[providerIndex + 1], "Sqlite", StringComparison.OrdinalIgnoreCase))
    {
        return false;
    }

    var directoryIndex = Array.IndexOf(arguments, "--data-directory");
    if (directoryIndex >= 0)
    {
        if (directoryIndex == arguments.Length - 1 || string.IsNullOrWhiteSpace(arguments[directoryIndex + 1]))
        {
            return false;
        }

        dataDirectory = arguments[directoryIndex + 1];
    }

    return true;
}

static RelationalDatabaseOptions CreateOptions(string dataDirectory)
{
    Directory.CreateDirectory(dataDirectory);
    foreach (var (_, _, fileName) in DevelopmentDatabaseMap.All)
    {
        using var _ = File.Open(Path.Combine(dataDirectory, fileName),
            FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
    }

    return new RelationalDatabaseOptions
    {
        Provider = DatabaseProvider.Sqlite.ToString(),
        DataDirectory = dataDirectory,
        Connections = DevelopmentDatabaseMap.All.ToDictionary(entry => entry.ConnectionName,
            entry => $"Data Source={entry.FileName};Mode=ReadWrite;Foreign Keys=True;Pooling=False")
    };
}

// SQLite 는 표를 만들기 전에 파일 단위 설정을 먼저 걸어야 한다. 마이그레이션 스크립트에 넣을 수 없는 이유는
// PRAGMA 가 SQLite 전용이라 세 Provider 공통 스크립트를 오염시키기 때문이다.
static async Task PrepareSqliteAsync(IRelationalConnectionFactory connections, string connectionName)
{
    await using var connection = await connections.OpenAsync(connectionName);
    await ExecuteAsync(connection, "PRAGMA foreign_keys = ON;");
    await ExecuteAsync(connection, "PRAGMA journal_mode = WAL;");

    if (Convert.ToInt32(await ScalarAsync(connection, "PRAGMA foreign_keys;")) != 1)
    {
        throw new InvalidOperationException($"SQLite foreign_keys를 활성화하지 못했다: {connectionName}");
    }
}

static async Task<object?> ScalarAsync(DbConnection connection, string sql, params (string Name, object? Value)[] parameters)
{
    await using var command = connection.CreateCommand();
    command.CommandText = sql;
    AddParameters(command, parameters);
    return await command.ExecuteScalarAsync();
}

static async Task ExecuteAsync(DbConnection connection, string sql, params (string Name, object? Value)[] parameters)
{
    await using var command = connection.CreateCommand();
    command.CommandText = sql;
    AddParameters(command, parameters);
    await command.ExecuteNonQueryAsync();
}

static void AddParameters(DbCommand command, IEnumerable<(string Name, object? Value)> parameters)
{
    foreach (var (name, value) in parameters)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.Value = value ?? DBNull.Value;
        command.Parameters.Add(parameter);
    }
}

// 논리 연결 이름 -> (SQLite 파일, 마이그레이션 폴더). 개발 환경은 월드 DB 두 벌을 같은 game 사다리로 만든다.
static class DevelopmentDatabaseMap
{
    public static readonly (string ConnectionName, string Database, string FileName)[] All =
    [
        ("Account", "account", "account.db"),
        ("Master", "master", "master.db"),
        ("GameWorld1", "game", "game-world-1.db"),
        ("GameWorld2", "game", "game-world-2.db"),
        ("Log", "log", "log.db"),
    ];
}
