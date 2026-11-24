using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using SharedPersistence;

namespace DBWorkerServer;

/// <summary>
/// SQL 문에 박아 둔 표·열 이름을 DB 방언에 맞게 감싼다.
///
/// 예전에는 DbCommand 를 만들 때마다 식별자 수만큼(저장소에 따라 55~70회) <c>Regex.Replace</c> 를 돌렸다.
/// SQL 문은 호출 지점마다 상수인데도 매번 처음부터 다시 계산한 셈이다.
///
/// 지금은 두 겹으로 막는다.
///   1. 식별자 묶음마다 정규식을 <b>하나</b>만 만들어 한 번에 훑는다. 55번 훑던 것이 1번이 된다.
///   2. 바꾼 결과를 캐시한다. 두 번째 호출부터는 사전 조회 한 번이다.
///
/// 캐시 열쇠에 식별자 묶음을 <b>참조로</b> 넣는다. 저장소마다 묶음이 다르므로 같은 SQL 문이라도
/// 결과가 다를 수 있고, 묶음은 저장소의 <c>static readonly</c> 배열이라 참조가 안정적이다.
///
/// 캐시에 상한을 두는 이유는 일부 SQL 이 목록 길이에 따라 문자열이 달라지기 때문이다
/// (예: <c>MapId IN (1,2)</c>). 상한을 넘으면 캐시에 넣지 않고 계산만 한다 — 느려질 뿐 틀리지는 않는다.
/// </summary>
internal static class SqlIdentifierQuoter
{
    private const int MaxCachedStatements = 4096;

    private static readonly ConcurrentDictionary<(DatabaseProvider Provider, IReadOnlyList<string> Identifiers, string Sql), string> Cache =
        new();
    private static readonly ConcurrentDictionary<IReadOnlyList<string>, Regex> Patterns = new();

    public static string Quote(string sql, IDatabaseDialect dialect, IReadOnlyList<string> identifiers)
    {
        var key = (dialect.Provider, identifiers, sql);
        if (Cache.TryGetValue(key, out var cached))
        {
            return cached;
        }

        var quoted = PatternFor(identifiers).Replace(sql, match => dialect.QuoteIdentifier(match.Value));
        if (Cache.Count < MaxCachedStatements)
        {
            Cache[key] = quoted;
        }

        return quoted;
    }

    private static Regex PatternFor(IReadOnlyList<string> identifiers) => Patterns.GetOrAdd(identifiers, set =>
    {
        // 긴 이름을 먼저 놓는다. 정규식 선택지는 앞에서부터 맞는 것을 고르므로,
        // 순서를 뒤집으면 CharacterId 가 Character 로 잘려 이름의 일부만 감싸진다.
        var ordered = set.OrderByDescending(value => value.Length).ThenBy(value => value, StringComparer.Ordinal);
        return new Regex($@"(?<![@\w])(?:{string.Join('|', ordered.Select(Regex.Escape))})(?!\w)",
            RegexOptions.CultureInvariant | RegexOptions.Compiled);
    });
}
