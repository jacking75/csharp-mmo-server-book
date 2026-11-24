using System.Data.Common;

using SharedObservability;
using SharedProtocol;

namespace DBWorkerServer;

// ---- 공통 실행기 ----------------------------------------------------------------------------
public sealed partial class SocialRepository
{
    private DbCommand Command(DbConnection c, DbTransaction? t, string sql)
    {
        var command = c.CreateCommand();
        command.Transaction = t;
        command.CommandText = SqlIdentifierQuoter.Quote(sql, dialect, SqlIdentifiers);
        return command;
    }

    private async Task ReadAsync(DbConnection c, DbTransaction? t, string sql, CancellationToken token, Action<DbDataReader> read,
        params (string, object)[] parameters)
    {
        await using var command = Command(c, t, sql);
        foreach (var (name, value) in parameters)
        {
            Add(command, name, value);
        }

        await using var reader = await command.ExecuteReaderAsync(token);
        while (await reader.ReadAsync(token))
        {
            read(reader);
        }
    }

    private async Task<int> ExecuteAsync(DbConnection c, DbTransaction? t, string sql, CancellationToken token,
        params (string, object)[] parameters)
    {
        await using var command = Command(c, t, sql);
        foreach (var (name, value) in parameters)
        {
            Add(command, name, value);
        }

        return await command.ExecuteNonQueryAsync(token);
    }

    private async Task<object?> ScalarAsync(DbConnection c, DbTransaction? t, string sql, CancellationToken token,
        params (string, object)[] parameters)
    {
        await using var command = Command(c, t, sql);
        foreach (var (name, value) in parameters)
        {
            Add(command, name, value);
        }

        return await command.ExecuteScalarAsync(token);
    }

    private static void Add(DbCommand command, string name, object value)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.Value = value;
        command.Parameters.Add(parameter);
    }

    private CharacterServiceResponse<SocialStateData> FailFromDatabase(Exception exception, string operation)
    {
        var kind = dialect.Classify(exception);
        _metrics.DatabaseError(RepositoryName, kind);
        if (LogThrottle.Shared.TryPass($"db:SocialRepository:{operation}:{kind}", out var suppressed))
        {
            _logger.LogError(exception, "[SocialRepository.{Operation}] Database exception. Kind: {Kind} Suppressed: {Suppressed}",
                operation, kind, suppressed);
        }

        return Fail(SocialResult.Unavailable);
    }

    private static CharacterServiceResponse<SocialStateData> Fail(SocialResult result)
        => new() { Result = (int)result, Data = new SocialStateData() };
}
