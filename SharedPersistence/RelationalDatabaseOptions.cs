using Microsoft.Data.Sqlite;

namespace SharedPersistence;

public sealed class RelationalDatabaseOptions
{
    public const string SectionName = "RelationalDatabase";

    public string Provider { get; set; } = string.Empty;
    public string? DataDirectory { get; set; }
    public Dictionary<string, string> Connections { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// 논리 DB의 읽기 전용 복제본 주소. 설정하지 않은 논리 DB는 읽기도 원본으로 간다.
    ///
    /// 복제는 항상 늦는다. 그래서 "쓰고 바로 읽는" 경로에는 절대 쓰지 않는다 —
    /// 이 프로젝트에서 복제본을 쓰는 것은 기획 자료(Master)뿐이고, 그 규칙은
    /// <see cref="IRelationalConnectionFactory.OpenReadAsync"/> 를 부르는 자리에서 지킨다.
    /// </summary>
    public Dictionary<string, string> ReadReplicas { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// 커넥션 풀 상한. 0 이하이면 provider 기본값(둘 다 100)을 그대로 쓴다.
    ///
    /// 상한이 필요한 이유는 DB가 아니라 서버 쪽에 있다. 풀이 무제한이면 DB가 느려진 순간
    /// 모든 요청이 새 연결을 열어 DB의 접속 상한을 먼저 밀어 버리고, 그때는 이미 회복 경로가 없다.
    /// 상한이 있으면 초과분은 풀에서 기다리다 타임아웃으로 떨어진다 — 그쪽이 다루기 쉬운 실패다.
    /// DBWorker의 동시 DB 요청 제한기(DbRequestLimiter)도 이 값을 그대로 쓴다 —
    /// 제한기를 통과한 요청이 풀에서 또 줄 서는 일이 없다. 기본값 64는 출발점이고, DB 서버의 접속 상한과 부하 측정으로 정한다.
    /// SQLite에는 뜻이 없어 적용하지 않는다.
    /// </summary>
    public int MaxPoolSize { get; set; } = 64;

    /// <summary>MaxPoolSize를 0 이하로 두었을 때 드라이버(MySqlConnector·Npgsql)가 쓰는 풀 상한.</summary>
    public const int ProviderDefaultPoolSize = 100;

    /// <summary>
    /// DB 연결을 여는 시한(초). 0 이하이면 드라이버 기본값(15초)이다.
    /// 호출자(Field→DBWorker, CharacterInfo→DBWorker)가 3초 뒤 포기하므로 그보다 짧게 둔다 —
    /// 호출자가 떠난 뒤에도 DBWorker가 연결을 기다리며 풀을 붙잡는 일을 막는다.
    /// </summary>
    public int ConnectTimeoutSeconds { get; set; } = 3;

    /// <summary>
    /// SQL 문장 하나의 실행 시한(초). 0 이하이면 드라이버 기본값(30초)이다.
    /// 호출자의 3초보다는 길게 둔다 — 짧으면 정상적으로 느린 문장(랭킹 스냅샷, 영수증 정리)까지 끊는다.
    /// 마이그레이션처럼 오래 걸릴 수 있는 일을 하는 도구는 이 값을 따로 올린다.
    /// </summary>
    public int CommandTimeoutSeconds { get; set; } = 10;

    public DatabaseProvider GetProvider()
    {
        return Provider.ToLowerInvariant() switch
        {
            "sqlite" => DatabaseProvider.Sqlite,
            "mysql" => DatabaseProvider.MySql,
            "postgresql" => DatabaseProvider.PostgreSql,
            _ => throw new InvalidOperationException($"지원하지 않는 관계형 DB Provider다: {Provider}")
        };
    }

    public string GetConnectionString(string logicalName)
    {
        if (!Connections.TryGetValue(logicalName, out var connectionString) || string.IsNullOrWhiteSpace(connectionString))
        {
            throw new InvalidOperationException($"관계형 DB 연결 설정이 없다: {logicalName}");
        }

        return Normalize(logicalName, connectionString);
    }

    /// <summary>
    /// 복제본으로 읽어도 되는 논리 DB.
    ///
    /// 복제는 <b>항상 늦는다</b>. 그래서 "복제본을 쓸 수 있는가"는 성능이 아니라 자료의 성질이 정한다 —
    /// 기획 자료(Master)는 기동 중에 바뀌지 않으므로 몇 초 늦어도 답이 같다. 반대로 캐릭터 상태(Game)와
    /// 계정(Account)은 쓰고 바로 읽는 경로가 있어, 한 번이라도 늦으면 "방금 산 아이템이 없다"가 된다.
    ///
    /// 목록을 <b>코드에 둔 이유</b>는 설정으로 두면 언젠가 누가 Game 을 넣기 때문이다. 그 실수는
    /// 조용하고(에러가 아니라 옛 값이 온다) 재현이 어렵다. 범위를 넓히려면 이 줄을 고치고,
    /// 그때 왜 안전한지를 함께 적는다.
    /// </summary>
    private static readonly HashSet<string> ReplicaSafeDatabases = new(StringComparer.OrdinalIgnoreCase) { "Master" };

    /// <summary>읽기 전용 경로가 쓸 주소. 복제본이 없으면 원본과 같다.</summary>
    public string GetReadConnectionString(string logicalName)
    {
        if (!ReadReplicas.TryGetValue(logicalName, out var replica) || string.IsNullOrWhiteSpace(replica))
        {
            return GetConnectionString(logicalName);
        }

        if (!ReplicaSafeDatabases.Contains(logicalName))
        {
            throw new InvalidOperationException(
                $"복제 지연을 견디지 못하는 논리 DB에 읽기 복제본이 설정됐다: {logicalName}. "
                + $"복제본으로 읽어도 되는 것은 {string.Join(", ", ReplicaSafeDatabases)} 뿐이다.");
        }

        return Normalize(logicalName, replica);
    }

    // 설정 값을 연결 문자열 뒤에 덧붙인다. 같은 열쇠가 문자열에 이미 있어도 뒤의 것(설정)이 이긴다 —
    // 한 클러스터의 한도는 연결 문자열이 아니라 이 설정 한 곳에서 정한다. 열쇠 이름은 드라이버마다 다르다.
    private string AppendLimits(string connectionString)
    {
        var mySql = GetProvider() == DatabaseProvider.MySql;
        var limits = new List<string>();

        if (MaxPoolSize > 0)
        {
            limits.Add($"Maximum Pool Size={MaxPoolSize}");
        }

        if (ConnectTimeoutSeconds > 0)
        {
            limits.Add($"{(mySql ? "Connection Timeout" : "Timeout")}={ConnectTimeoutSeconds}");
        }

        if (CommandTimeoutSeconds > 0)
        {
            limits.Add($"{(mySql ? "Default Command Timeout" : "Command Timeout")}={CommandTimeoutSeconds}");
        }

        return limits.Count == 0 ? connectionString : $"{connectionString.TrimEnd(';')};{string.Join(';', limits)}";
    }

    private string Normalize(string logicalName, string connectionString)
    {
        if (GetProvider() != DatabaseProvider.Sqlite)
        {
            return AppendLimits(connectionString);
        }

        if (string.IsNullOrWhiteSpace(DataDirectory))
        {
            throw new InvalidOperationException("Sqlite Provider에는 DataDirectory 설정이 필요하다.");
        }

        var builder = new SqliteConnectionStringBuilder(connectionString);
        if (string.IsNullOrWhiteSpace(builder.DataSource))
        {
            throw new InvalidOperationException($"Sqlite Data Source가 없다: {logicalName}");
        }

        if (builder.DataSource != ":memory:")
        {
            builder.DataSource = ResolveInsideDataDirectory(logicalName, DataDirectory, builder.DataSource);
        }

        if (builder.Mode == SqliteOpenMode.ReadWriteCreate)
        {
            builder.Mode = SqliteOpenMode.ReadWrite;
        }

        if (builder.DefaultTimeout <= 0)
        {
            builder.DefaultTimeout = 5;
        }

        return builder.ToString();
    }

    // Sqlite 파일 경로를 절대 경로로 바꾸고, DataDirectory 밖을 가리키면 거부한다.
    private static string ResolveInsideDataDirectory(string logicalName, string configuredDataDirectory, string configuredDataSource)
    {
        var dataDirectory = Path.GetFullPath(configuredDataDirectory);
        var dataSource = Path.IsPathRooted(configuredDataSource)
            ? Path.GetFullPath(configuredDataSource)
            : Path.GetFullPath(Path.Combine(dataDirectory, configuredDataSource));
        var dataDirectoryWithSeparator = dataDirectory.EndsWith(Path.DirectorySeparatorChar)
            ? dataDirectory
            : dataDirectory + Path.DirectorySeparatorChar;

        if (!dataSource.StartsWith(dataDirectoryWithSeparator, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"Sqlite Data Source가 DataDirectory 밖을 가리킨다: {logicalName}");
        }

        return dataSource;
    }
}

public enum DatabaseProvider
{
    Sqlite,
    MySql,
    PostgreSql
}
