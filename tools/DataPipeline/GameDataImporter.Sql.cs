using System.Data.Common;

namespace DataPipeline;

// 세 provider 공통으로 도는 SQL 조각(upsert·키 읽기·지우기·실행).
public sealed partial class GameDataImporter
{
    private async Task<int> RemoveAbsentAsync(DbConnection connection, DbTransaction transaction, string table, string[] keyColumns,
        IEnumerable<long[]> csvKeys, CancellationToken token)
    {
        var inCsv = csvKeys.Select(key => string.Join(',', key)).ToHashSet();
        var removed = 0;

        foreach (var key in await ReadKeysAsync(connection, transaction, table, keyColumns, false, token))
        {
            if (inCsv.Contains(string.Join(',', key)))
            {
                continue;
            }

            var where = string.Join(" AND ", keyColumns.Select((column, index) => $"{Q(column)}=@k{index}"));
            removed += await ExecuteAsync(connection, transaction, $"DELETE FROM {Q(table)} WHERE {where}", token,
                [.. key.Select((value, index) => ($"@k{index}", (object)value))]);
        }

        return removed;
    }

    private async Task<List<long[]>> ReadKeysAsync(DbConnection connection, DbTransaction transaction, string table, string[] keyColumns,
        bool onlyEnabled, CancellationToken token)
    {
        var columns = string.Join(",", keyColumns.Select(Q));
        var filter = !onlyEnabled ? string.Empty : $" WHERE {Q("Enabled")}=1";

        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"SELECT {columns} FROM {Q(table)}{filter}";

        var keys = new List<long[]>();
        await using var reader = await command.ExecuteReaderAsync(token);
        while (await reader.ReadAsync(token))
        {
            keys.Add([.. keyColumns.Select((_, index) => Convert.ToInt64(reader.GetValue(index)))]);
        }

        return keys;
    }

    private string Q(string identifier) => dialect.QuoteIdentifier(identifier);

    // 세 provider 모두에서 도는 upsert. MERGE·ON CONFLICT 는 문법이 갈라지므로 UPDATE 후 없으면 INSERT 로 한다.
    // 파이프라인은 배포 때만 도는 도구라 왕복 두 번의 비용이 문제되지 않는다.
    private async Task<int> UpsertAsync(DbConnection connection, DbTransaction transaction, string table,
        string[] keys, (string Column, object Value)[] values, CancellationToken token)
    {
        var updates = values.Where(value => !keys.Contains(value.Column)).ToArray();
        var where = string.Join(" AND ", keys.Select(key => $"{dialect.QuoteIdentifier(key)}=@{key}"));

        if (updates.Length > 0)
        {
            var set = string.Join(",", updates.Select(value => $"{dialect.QuoteIdentifier(value.Column)}=@{value.Column}"));
            var updated = await ExecuteAsync(connection, transaction,
                $"UPDATE {dialect.QuoteIdentifier(table)} SET {set} WHERE {where}", token,
                [.. values.Select(value => ($"@{value.Column}", value.Value))]);
            if (updated > 0)
            {
                return updated;
            }
        }

        var columns = string.Join(",", values.Select(value => dialect.QuoteIdentifier(value.Column)));
        var parameters = string.Join(",", values.Select(value => $"@{value.Column}"));
        return await ExecuteAsync(connection, transaction,
            $"INSERT INTO {dialect.QuoteIdentifier(table)} ({columns}) SELECT {parameters}"
            + $" WHERE NOT EXISTS (SELECT 1 FROM {dialect.QuoteIdentifier(table)} WHERE {where})", token,
            [.. values.Select(value => ($"@{value.Column}", value.Value))]);
    }

    private static async Task<int> ExecuteAsync(DbConnection connection, DbTransaction transaction, string sql,
        CancellationToken token, params (string Name, object Value)[] parameters)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;

        foreach (var (name, value) in parameters)
        {
            var parameter = command.CreateParameter();
            parameter.ParameterName = name;
            parameter.Value = value;
            command.Parameters.Add(parameter);
        }

        return await command.ExecuteNonQueryAsync(token);
    }
}
