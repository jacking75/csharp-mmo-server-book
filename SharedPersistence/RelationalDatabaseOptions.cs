using Microsoft.Data.Sqlite;

namespace SharedPersistence;

public sealed class RelationalDatabaseOptions
{
    public const string SectionName = "RelationalDatabase";

    public string Provider { get; set; } = string.Empty;
    public string? DataDirectory { get; set; }
    public Dictionary<string, string> Connections { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// 논리 DB의 읽기 전용 복제본 주소(X03). 설정하지 않은 논리 DB는 읽기도 원본으로 간다.
    ///
    /// 복제는 항상 늦는다. 그래서 "쓰고 바로 읽는" 경로에는 절대 쓰지 않는다 —
    /// 이 프로젝트에서 복제본을 쓰는 것은 기획 자료(Master)뿐이고, 그 규칙은
    /// <see cref="IRelationalConnectionFactory.OpenReadAsync"/> 를 부르는 자리에서 지킨다.
    /// </summary>
    public Dictionary<string, string> ReadReplicas { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// 커넥션 풀 상한(X03). 0 이하이면 provider 기본값을 그대로 쓴다.
    ///
    /// 상한이 필요한 이유는 DB가 아니라 서버 쪽에 있다. 풀이 무제한이면 DB가 느려진 순간
    /// 모든 요청이 새 연결을 열어 DB의 접속 상한을 먼저 밀어 버리고, 그때는 이미 회복 경로가 없다.
    /// 상한이 있으면 초과분은 풀에서 기다리다 타임아웃으로 떨어진다 — 그쪽이 다루기 쉬운 실패다.
    /// SQLite에는 뜻이 없어 적용하지 않는다.
    /// </summary>
    public int MaxPoolSize { get; set; }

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

    /// <summary>읽기 전용 경로가 쓸 주소. 복제본이 없으면 원본과 같다(X03).</summary>
    public string GetReadConnectionString(string logicalName)
        => ReadReplicas.TryGetValue(logicalName, out var replica) && !string.IsNullOrWhiteSpace(replica)
            ? Normalize(logicalName, replica)
            : GetConnectionString(logicalName);

    private string Normalize(string logicalName, string connectionString)
    {
        if (GetProvider() != DatabaseProvider.Sqlite)
        {
            return MaxPoolSize > 0
                ? $"{connectionString.TrimEnd(';')};Maximum Pool Size={MaxPoolSize}"
                : connectionString;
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
            var dataDirectory = Path.GetFullPath(DataDirectory);
            var dataSource = Path.IsPathRooted(builder.DataSource)
                ? Path.GetFullPath(builder.DataSource)
                : Path.GetFullPath(Path.Combine(dataDirectory, builder.DataSource));
            var dataDirectoryWithSeparator = dataDirectory.EndsWith(Path.DirectorySeparatorChar)
                ? dataDirectory
                : dataDirectory + Path.DirectorySeparatorChar;

            if (!dataSource.StartsWith(dataDirectoryWithSeparator, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException($"Sqlite Data Source가 DataDirectory 밖을 가리킨다: {logicalName}");
            }

            builder.DataSource = dataSource;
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
}

public enum DatabaseProvider
{
    Sqlite,
    MySql,
    PostgreSql
}
