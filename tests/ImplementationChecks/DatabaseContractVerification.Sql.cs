using System.Data.Common;
using SharedPersistence;

// SQL 실행 도우미와 Provider 별 dialect.
internal static partial class DatabaseContractVerification
{
    private static IDatabaseDialect CreateDialect(DatabaseProvider provider) => provider switch
    {
        DatabaseProvider.Sqlite => new SqliteDatabaseDialect(),
        DatabaseProvider.MySql => new MySqlDatabaseDialect(),
        DatabaseProvider.PostgreSql => new PostgreSqlDatabaseDialect(),
        _ => throw new InvalidOperationException()
    };

    private static async Task<int> ExecuteAsync(DbConnection connection, string sql, params (string Name, object Value)[] parameters)
        => await ExecuteAsync(connection, sql, null, parameters);

    private static async Task<int> ExecuteAsync(
        DbConnection connection,
        string sql,
        DbTransaction? transaction,
        params (string Name, object Value)[] parameters)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.Transaction = transaction;
        AddParameters(command, parameters);
        return await command.ExecuteNonQueryAsync();
    }

    private static async Task<object?> ScalarAsync(
        DbConnection connection,
        string sql,
        params (string Name, object Value)[] parameters)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        AddParameters(command, parameters);
        return await command.ExecuteScalarAsync();
    }

    private static void AddParameters(DbCommand command, IEnumerable<(string Name, object Value)> parameters)
    {
        foreach (var (name, value) in parameters)
        {
            var parameter = command.CreateParameter();
            parameter.ParameterName = name;
            parameter.Value = value;
            command.Parameters.Add(parameter);
        }
    }
}
