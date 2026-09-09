using System.Security.Cryptography;
using System.Text;

using SharedPersistence;

namespace DatabaseMigrator;

/// <summary>마이그레이션 하나. 파일 이름의 앞 4자리가 순서고, 파일 전체가 곧 정체성이다.</summary>
/// <param name="Id">파일 이름에서 확장자만 뗀 것. 예: <c>0002_password_hash</c>. 저널의 기본 키다.</param>
/// <param name="Checksum">up 스크립트의 SHA-256. 이미 적용된 스크립트를 나중에 고치면 여기서 걸린다.</param>
/// <param name="UpPath">적용 스크립트 경로.</param>
/// <param name="DownPath">되돌리기 스크립트 경로. 짝이 없으면 null이고, 그 마이그레이션은 되돌릴 수 없다.</param>
public sealed record Migration(string Id, string Checksum, string UpPath, string? DownPath)
{
    public int Order => int.Parse(Id.AsSpan(0, 4));
}

/// <summary>
/// <c>database/migrations/{provider}/{database}/</c> 를 읽어 순서대로 늘어놓는다.
/// 번호는 논리 DB 안에서만 센다 — 예전에는 번호가 전역이라 account·master·game 세 사다리가
/// 같은 번호를 서로 다른 뜻으로 써서 002·003이 둘 다 v2였다(O03).
/// </summary>
public static class MigrationCatalog
{
    public static readonly string[] Databases = ["account", "master", "game", "log"];

    public static string ProviderFolder(DatabaseProvider provider) => provider switch
    {
        DatabaseProvider.Sqlite => "sqlite",
        DatabaseProvider.MySql => "mysql",
        DatabaseProvider.PostgreSql => "postgresql",
        _ => throw new InvalidOperationException($"지원하지 않는 관계형 DB Provider다: {provider}")
    };

    public static IReadOnlyList<Migration> Load(string repositoryRoot, DatabaseProvider provider, string database)
    {
        var directory = Path.Combine(repositoryRoot, "database", "migrations", ProviderFolder(provider), database);
        if (!Directory.Exists(directory)) throw new InvalidOperationException($"마이그레이션 디렉터리가 없다: {directory}");

        var migrations = new List<Migration>();
        foreach (var path in Directory.EnumerateFiles(directory, "*.sql").OrderBy(Path.GetFileName, StringComparer.Ordinal))
        {
            var id = Path.GetFileNameWithoutExtension(path);
            if (id.Length < 5 || !int.TryParse(id.AsSpan(0, 4), out _) || id[4] != '_')
                throw new InvalidOperationException($"마이그레이션 파일 이름은 NNNN_이름.sql 이어야 한다: {path}");
            var down = Path.Combine(directory, "down", id + ".sql");
            migrations.Add(new Migration(id, Checksum(path), path, File.Exists(down) ? down : null));
        }

        if (migrations.Count == 0) throw new InvalidOperationException($"마이그레이션이 하나도 없다: {directory}");
        var duplicated = migrations.GroupBy(migration => migration.Order).FirstOrDefault(group => group.Count() > 1);
        if (duplicated is not null)
            throw new InvalidOperationException($"같은 번호를 쓰는 마이그레이션이 있다: {string.Join(", ", duplicated.Select(migration => migration.Id))}");
        return migrations;
    }

    private static string Checksum(string path)
        // 줄 끝 문자는 내용이 아니다. 같은 스크립트가 CRLF·LF로 갈려 체크섬이 달라지면 적용된 DB가 전부 거짓 경보를 낸다.
        => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(File.ReadAllText(path).ReplaceLineEndings("\n")))).ToLowerInvariant();
}
