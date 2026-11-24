using System.Data.Common;

using SharedPersistence;

namespace DatabaseMigrator;

// 저널(SchemaMigration)과 단계 기록(SchemaMigrationStep) 표를 만들고 읽는 부분.
public sealed partial class MigrationRunner
{
    private async Task<Dictionary<int, string>> RecordedStepsAsync(DbConnection connection, string migrationId, CancellationToken token)
    {
        var steps = new Dictionary<int, string>();

        await using var command = connection.CreateCommand();
        command.CommandText = $"SELECT {Quote("StepNo")},{Quote("StatementHash")} FROM {Quote(StepTable)} WHERE {Quote("MigrationId")}=@id";
        var parameter = command.CreateParameter();
        parameter.ParameterName = "@id";
        parameter.Value = migrationId;
        command.Parameters.Add(parameter);

        await using var reader = await command.ExecuteReaderAsync(token);
        while (await reader.ReadAsync(token))
        {
            steps[reader.GetInt32(0)] = reader.GetString(1).Trim();
        }

        return steps;
    }

    private async Task EnsureJournalAsync(DbConnection connection, CancellationToken token)
    {
        var idType = dialect.Provider == DatabaseProvider.Sqlite ? "TEXT" : "VARCHAR(64)";
        var suffix = dialect.Provider == DatabaseProvider.MySql
            ? " ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_bin"
            : string.Empty;

        await ExecuteAsync(connection, null,
            $"CREATE TABLE IF NOT EXISTS {Quote(JournalTable)} ("
            + $"{Quote("MigrationId")} {idType} NOT NULL PRIMARY KEY,"
            + $"{Quote("Checksum")} CHAR(64) NOT NULL,"
            + $"{Quote("AppliedAtUnixMs")} BIGINT NOT NULL){suffix}", token);

        if (_recordSteps)
        {
            await ExecuteAsync(connection, null,
                $"CREATE TABLE IF NOT EXISTS {Quote(StepTable)} ("
                + $"{Quote("MigrationId")} {idType} NOT NULL,"
                + $"{Quote("StepNo")} INT NOT NULL,"
                + $"{Quote("StatementHash")} CHAR(64) NOT NULL,"
                + $"PRIMARY KEY ({Quote("MigrationId")},{Quote("StepNo")})){suffix}", token);
        }
    }

    private async Task<Dictionary<string, string>> AppliedAsync(DbConnection connection, CancellationToken token)
    {
        var applied = new Dictionary<string, string>(StringComparer.Ordinal);

        await using var command = connection.CreateCommand();
        command.CommandText = $"SELECT {Quote("MigrationId")},{Quote("Checksum")} FROM {Quote(JournalTable)}";

        await using var reader = await command.ExecuteReaderAsync(token);
        while (await reader.ReadAsync(token))
        {
            applied[reader.GetString(0)] = reader.GetString(1).Trim();
        }

        return applied;
    }

    private string Quote(string identifier) => dialect.QuoteIdentifier(identifier);

    private static async Task ExecuteAsync(DbConnection connection, DbTransaction? transaction, string sql, CancellationToken token,
        params (string Name, object Value)[] parameters)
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

        await command.ExecuteNonQueryAsync(token);
    }
}
