using Microsoft.Data.Sqlite;

namespace SharedPersistence;

public sealed class RelationalDatabaseOptions
{
    public const string SectionName = "RelationalDatabase";

    public string Provider { get; set; } = string.Empty;
    public string? DataDirectory { get; set; }
    public Dictionary<string, string> Connections { get; set; } = new(StringComparer.OrdinalIgnoreCase);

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

        if (GetProvider() != DatabaseProvider.Sqlite)
        {
            return connectionString;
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
