using Microsoft.Data.Sqlite;

// SQLite 백업·검증 도구.
//
// MySQL·PostgreSQL 은 mysqldump·pg_dump 라는 외부 명령이 있어 PowerShell 이 바로 부를 수 있지만,
// SQLite 에는 그런 명령이 없고 VACUUM INTO 를 부르려면 드라이버가 필요하다.
// Windows PowerShell 5.1 은 .NET Framework 위에서 돌아 .NET 11 드라이버를 못 읽으므로
// 그 한 조각만 여기로 뺀다. 백업 절차 전체는 tools/ops/*.ps1 이 조립한다.
//
//   dotnet DatabaseBackup.dll --backup --source game-world-1.db --target backup/game-world-1.db
//   dotnet DatabaseBackup.dll --count  --source game-world-1.db --table Character
//   dotnet DatabaseBackup.dll --fingerprint --source game-world-1.db     (표마다 행 수와 내용 해시)
//   dotnet DatabaseBackup.dll --integrity --source game-world-1.db       (PRAGMA integrity_check)
//   dotnet DatabaseBackup.dll --encrypt --source a.db --target a.db.enc --key-env MMORPG_BACKUP_KEY
//   dotnet DatabaseBackup.dll --decrypt --source a.db.enc --target a.db --key-env MMORPG_BACKUP_KEY
// 암호화는 SQLite 와 무관한 파일 단위 기능이다 — mysqldump·pg_dump 결과에도 같은 도구를 쓴다.
try
{
    var arguments = Parse(args);
    var source = Required(arguments, "source");

    if (arguments.ContainsKey("encrypt") || arguments.ContainsKey("decrypt"))
    {
        return RunCrypto(arguments, source);
    }

    if (arguments.ContainsKey("integrity"))
    {
        return RunIntegrity(source);
    }

    if (arguments.ContainsKey("fingerprint"))
    {
        return RunFingerprint(source);
    }

    if (arguments.ContainsKey("backup"))
    {
        return RunBackup(arguments, source);
    }

    if (arguments.ContainsKey("count"))
    {
        return RunCount(arguments, source);
    }

    throw new InvalidOperationException(
        "사용법: --backup|--encrypt|--decrypt --source <파일> --target <파일> | --count --source <파일> --table <표>"
        + " | --fingerprint|--integrity --source <파일>");
}
catch (Exception exception)
{
    Console.Error.WriteLine(exception.Message);
    return 1;
}

static int RunCrypto(Dictionary<string, string> arguments, string source)
{
    var passphrase = Environment.GetEnvironmentVariable(Required(arguments, "key-env"));
    if (string.IsNullOrEmpty(passphrase))
    {
        throw new InvalidOperationException("백업 키 환경변수가 비어 있다.");
    }

    if (arguments.ContainsKey("encrypt"))
    {
        BackupCrypto.Encrypt(source, Required(arguments, "target"), passphrase);
    }
    else
    {
        BackupCrypto.Decrypt(source, Required(arguments, "target"), passphrase);
    }

    return 0;
}

static int RunIntegrity(string source)
{
    using var connection = Open(source, readOnly: true);
    using var command = connection.CreateCommand();
    command.CommandText = "PRAGMA integrity_check;";

    var result = Convert.ToString(command.ExecuteScalar());
    Console.WriteLine(result);
    return result == "ok" ? 0 : 1;
}

static int RunFingerprint(string source)
{
    using var connection = Open(source, readOnly: true);
    foreach (var line in DatabaseFingerprint.Compute(connection))
    {
        Console.WriteLine(line);
    }

    return 0;
}

static int RunBackup(Dictionary<string, string> arguments, string source)
{
    var target = Required(arguments, "target");

    // VACUUM INTO 는 서비스를 멈추지 않고 일관된 사본을 만든다. 파일을 그냥 복사하면
    // WAL 에만 있는 최근 트랜잭션이 빠지거나 반쯤 쓰인 페이지를 담게 된다.
    if (File.Exists(target))
    {
        File.Delete(target);
    }

    using var connection = Open(source, readOnly: true);
    using var command = connection.CreateCommand();
    command.CommandText = "VACUUM INTO $target;";
    command.Parameters.AddWithValue("$target", Path.GetFullPath(target));
    command.ExecuteNonQuery();

    Console.WriteLine(new FileInfo(target).Length);
    return 0;
}

static int RunCount(Dictionary<string, string> arguments, string source)
{
    // 표 이름은 인자로 들어오므로 파라미터로 묶을 수 없다. 식별자 문자만 허용해 SQL 주입을 막는다.
    var table = Required(arguments, "table");
    if (!table.All(character => char.IsLetterOrDigit(character) || character == '_'))
    {
        throw new InvalidOperationException("--table must be a plain identifier.");
    }

    using var connection = Open(source, readOnly: true);
    using var command = connection.CreateCommand();
    command.CommandText = $"SELECT COUNT(*) FROM \"{table}\";";
    Console.WriteLine(Convert.ToInt64(command.ExecuteScalar()));
    return 0;
}

static SqliteConnection Open(string path, bool readOnly)
{
    var connection = new SqliteConnection(new SqliteConnectionStringBuilder
    {
        DataSource = Path.GetFullPath(path),
        Mode = readOnly ? SqliteOpenMode.ReadOnly : SqliteOpenMode.ReadWrite,
    }.ToString());
    connection.Open();
    return connection;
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
