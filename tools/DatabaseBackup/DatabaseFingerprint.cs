using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;

/// <summary>
/// DB 내용의 지문. 표마다 "표 이름, 행 수, 모든 행의 SHA-256" 한 줄을 만든다.
///
/// 복구 훈련의 판정에 쓴다. 행 수만 비교하면 같은 개수의 다른 내용(복구가 엉뚱한 시점이나 일부만 되돌린 경우)을
/// 놓친다. 내용 해시는 그것을 잡는다. 행은 모든 열 순서로 정렬해 같은 내용이면 항상 같은 해시가 나오게 한다.
/// 저널 표(SchemaMigration)의 적용 시각처럼 환경마다 다른 값도 그대로 들어가므로, 같은 파일의 백업 전후 비교에만 쓴다.
/// </summary>
internal static class DatabaseFingerprint
{
    public static IEnumerable<string> Compute(SqliteConnection connection)
    {
        foreach (var table in UserTables(connection))
        {
            var columns = Columns(connection, table);
            using var command = connection.CreateCommand();
            var quoted = string.Join(",", columns.Select(Quote));
            command.CommandText = $"SELECT {quoted} FROM {Quote(table)} ORDER BY {quoted};";

            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var rows = 0L;
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                rows++;
                for (var index = 0; index < reader.FieldCount; index++)
                {
                    // 값 사이에 구분자와 종류 표시를 넣어 ("ab","c")와 ("a","bc")가 같은 해시가 되지 않게 한다.
                    var text = reader.IsDBNull(index) ? "\u0000null"
                        : reader.GetValue(index) is byte[] bytes ? "\u0001" + Convert.ToHexString(bytes)
                        : "\u0002" + Convert.ToString(reader.GetValue(index), System.Globalization.CultureInfo.InvariantCulture);
                    hash.AppendData(Encoding.UTF8.GetBytes(text));
                    hash.AppendData([0x1F]);
                }

                hash.AppendData([0x1E]);
            }

            yield return $"{table}\t{rows}\t{Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant()}";
        }
    }

    private static List<string> UserTables(SqliteConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT name FROM sqlite_master WHERE type='table' AND name NOT LIKE 'sqlite_%' ORDER BY name;";
        using var reader = command.ExecuteReader();
        var tables = new List<string>();
        while (reader.Read())
        {
            tables.Add(reader.GetString(0));
        }

        return tables;
    }

    private static List<string> Columns(SqliteConnection connection, string table)
    {
        using var command = connection.CreateCommand();
        command.CommandText = $"PRAGMA table_info({Quote(table)});";
        using var reader = command.ExecuteReader();
        var columns = new List<string>();
        while (reader.Read())
        {
            columns.Add(reader.GetString(1));
        }

        return columns;
    }

    // 표·열 이름은 DB 자신이 알려 준 것이지만 따옴표가 들어 있을 수 있으므로 식별자 규칙대로 감싼다.
    private static string Quote(string identifier) => "\"" + identifier.Replace("\"", "\"\"") + "\"";
}
