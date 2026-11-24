using System.Data.Common;
using SharedObservability;
using SharedPersistence;
using SharedProtocol;

namespace DBWorkerServer;

// 공통 실행기: DB 명령, 재시도, 실패 응답.
public sealed partial class NpcRepository
{
    private DbCommand Cmd(DbConnection c, DbTransaction? t, string sql)
    {
        var cmd = c.CreateCommand();
        cmd.Transaction = t;
        cmd.CommandText = SqlIdentifierQuoter.Quote(sql, dialect, SqlIdentifiers);
        return cmd;
    }

    private async Task<int> Execute(DbConnection c, DbTransaction? t, string sql, CancellationToken token,
        params (string, object)[] parameters)
    {
        await using var cmd = Cmd(c, t, sql);
        foreach (var (name, value) in parameters)
        {
            Add(cmd, name, value);
        }

        return await cmd.ExecuteNonQueryAsync(token);
    }

    private static void Add(DbCommand command, string name, object value)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.Value = value;
        command.Parameters.Add(parameter);
    }

    private async Task<CharacterServiceResponse<T>> RetryDatabaseFailureAsync<T>(
        Func<Task<CharacterServiceResponse<T>>> action, CancellationToken token)
    {
        CharacterServiceResponse<T>? last = null;
        for (var attempt = 1; attempt <= 3; attempt++)
        {
            token.ThrowIfCancellationRequested();
            last = await action();
            if (last.Result != (int)CharacterServiceResult.DatabaseFailure || attempt == 3)
            {
                return last;
            }

            _metrics.TransactionRetried(RepositoryName);
            await Task.Delay(RetryDelay(attempt), token);
        }

        return last!;
    }

    /// <summary>지수 백오프 + 지터. 같은 순간에 실패한 요청들이 한꺼번에 다시 몰리지 않게 한다.</summary>
    private static TimeSpan RetryDelay(int attempt) => TimeSpan.FromMilliseconds(20 * (1 << (attempt - 1)) + Random.Shared.Next(0, 20));

    /// <summary>DB 예외를 분류해 로그로 남긴다. 중복키는 다시 걸어도 같은 결과이므로 재시도 대상인 DatabaseFailure로 뭉개지 않는다.</summary>
    private CharacterServiceResponse<T> FailFromDatabase<T>(Exception exception, string operation)
    {
        var kind = dialect.Classify(exception);
        _metrics.DatabaseError(RepositoryName, kind);
        if (LogThrottle.Shared.TryPass($"db:NpcRepository:{operation}:{kind}", out var suppressed))
        {
            _logger.LogError(exception, "[NpcRepository.{Operation}] Database exception. Kind: {Kind} Suppressed: {Suppressed}",
                operation, kind, suppressed);
        }

        return Fail<T>(
            kind == DatabaseErrorKind.DuplicateKey ? CharacterServiceResult.RequestConflict : CharacterServiceResult.DatabaseFailure);
    }

    private static CharacterServiceResponse<T> Ok<T>(T data, string id = "")
        => new() { Result = 0, Data = data, RequestId = id };

    private static CharacterServiceResponse<T> Fail<T>(CharacterServiceResult error)
        => new() { Result = (int)error };
}
