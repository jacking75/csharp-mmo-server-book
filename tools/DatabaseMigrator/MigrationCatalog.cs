using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Text;

using SharedPersistence;

namespace DatabaseMigrator;

/// <summary>
/// 무중단 스키마 변경의 단계.
///
/// 상용에서 스키마를 바꾸는 순서는 언제나 셋이다 — <b>확장 → 이중 쓰기 → 축소</b>.
///   1. <b>확장</b>: 새 모양을 <i>더한다</i>. 옛 앱이 그대로 돈다. 열을 더하고, 색인을 만들고, 표를 만든다.
///   2. <b>이중 쓰기</b>: 새 앱을 한 대씩 굴린다. 그동안 옛 모양과 새 모양이 함께 쓰인다.
///   3. <b>축소</b>: 아무도 옛 모양을 쓰지 않게 된 뒤에 <i>지운다</i>.
///
/// 이 중에서 서비스를 멈추게 만드는 것은 <b>3번을 1번과 같이 배포하는 것</b> 하나다.
/// 그래서 이 도구는 축소를 자동으로 알아보고, 돌고 있는 DB 에는 명시적인 허락 없이 적용하지 않는다.
/// </summary>
public enum MigrationPhase
{
    /// <summary>더하기만 한다. 옛 앱이 그대로 돌므로 아무 때나 적용해도 된다.</summary>
    Expand,

    /// <summary>지우거나 이름을 바꾼다. 옛 앱이 아직 그 모양을 쓰고 있으면 그 순간 깨진다.</summary>
    Contract,
}

/// <summary>마이그레이션 하나. 파일 이름의 앞 4자리가 순서고, 파일 전체가 곧 정체성이다.</summary>
/// <param name="Id">파일 이름에서 확장자만 뗀 것. 예: <c>0002_password_hash</c>. 저널의 기본 키다.</param>
/// <param name="Checksum">up 스크립트의 SHA-256. 이미 적용된 스크립트를 나중에 고치면 여기서 걸린다.</param>
/// <param name="UpPath">적용 스크립트 경로.</param>
/// <param name="DownPath">되돌리기 스크립트 경로. 짝이 없으면 null이고, 그 마이그레이션은 되돌릴 수 없다.</param>
/// <param name="Phase">확장인가 축소인가. 스크립트 내용에서 판정하고, 머리말로 덮어쓸 수 있다.</param>
public sealed record Migration(string Id, string Checksum, string UpPath, string? DownPath, MigrationPhase Phase)
{
    public int Order => int.Parse(Id.AsSpan(0, 4));
}

/// <summary>
/// <c>database/migrations/{provider}/{database}/</c> 를 읽어 순서대로 늘어놓는다.
/// 번호는 논리 DB 안에서만 센다 — 예전에는 번호가 전역이라 account·master·game 세 사다리가
/// 같은 번호를 서로 다른 뜻으로 써서 002·003이 둘 다 v2였다.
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
        if (!Directory.Exists(directory))
        {
            throw new InvalidOperationException($"마이그레이션 디렉터리가 없다: {directory}");
        }

        var migrations = new List<Migration>();
        foreach (var path in Directory.EnumerateFiles(directory, "*.sql").OrderBy(Path.GetFileName, StringComparer.Ordinal))
        {
            var id = Path.GetFileNameWithoutExtension(path);
            if (id.Length < 5 || !int.TryParse(id.AsSpan(0, 4), out _) || id[4] != '_')
            {
                throw new InvalidOperationException($"마이그레이션 파일 이름은 NNNN_이름.sql 이어야 한다: {path}");
            }

            var down = Path.Combine(directory, "down", id + ".sql");
            var script = File.ReadAllText(path);
            migrations.Add(new Migration(id, ChecksumOf(script), path, File.Exists(down) ? down : null, PhaseOf(script)));
        }

        if (migrations.Count == 0)
        {
            throw new InvalidOperationException($"마이그레이션이 하나도 없다: {directory}");
        }

        var duplicated = migrations.GroupBy(migration => migration.Order).FirstOrDefault(group => group.Count() > 1);
        if (duplicated is not null)
        {
            throw new InvalidOperationException(
                $"같은 번호를 쓰는 마이그레이션이 있다: {string.Join(", ", duplicated.Select(migration => migration.Id))}");
        }

        return migrations;
    }

    public static string ChecksumOf(string script)
        // 줄 끝 문자는 내용이 아니다. 같은 스크립트가 CRLF·LF로 갈려 체크섬이 달라지면 적용된 DB가 전부 거짓 경보를 낸다.
        => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(script.ReplaceLineEndings("\n")))).ToLowerInvariant();

    /// <summary>
    /// 스크립트가 지우거나 이름을 바꾸면 축소다.
    ///
    /// <b>사람의 선언이 아니라 내용으로 판정한다.</b> 머리말에 적게 하면 언젠가 빠뜨리고,
    /// 빠뜨린 그 한 번이 바로 서비스를 멈추는 배포가 된다. 대신 판정이 지나칠 때를 위해
    /// <c>-- phase: expand</c> 한 줄로 덮어쓸 수 있게 두었다 — 그때는 왜 안전한지 그 자리에 함께 적는다.
    /// </summary>
    private static MigrationPhase PhaseOf(string script)
    {
        if (Regex.IsMatch(script, @"^\s*--\s*phase:\s*expand\b", RegexOptions.IgnoreCase | RegexOptions.Multiline))
        {
            return MigrationPhase.Expand;
        }

        return Regex.IsMatch(script, @"\b(DROP\s+(TABLE|COLUMN|INDEX|CONSTRAINT)|RENAME\s+(TO|COLUMN))\b", RegexOptions.IgnoreCase)
            ? MigrationPhase.Contract
            : MigrationPhase.Expand;
    }
}
