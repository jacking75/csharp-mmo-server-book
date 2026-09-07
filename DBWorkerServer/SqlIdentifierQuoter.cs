using System.Text.RegularExpressions;
using SharedPersistence;

namespace DBWorkerServer;

internal static partial class SqlIdentifierQuoter
{
    public static string Quote(string sql, IDatabaseDialect dialect, IReadOnlyList<string> identifiers)
    {
        foreach (var identifier in identifiers.OrderByDescending(value => value.Length))
        {
            sql = Regex.Replace(
                sql,
                $@"(?<![@\w]){Regex.Escape(identifier)}(?!\w)",
                dialect.QuoteIdentifier(identifier),
                RegexOptions.CultureInvariant);
        }

        return sql;
    }
}
