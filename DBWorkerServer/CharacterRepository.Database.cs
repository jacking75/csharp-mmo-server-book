using System.Data.Common;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using SharedObservability;
using SharedPersistence;
using SharedProtocol;

namespace DBWorkerServer;

// 공통 실행기: 멱등 영수증, DB 명령, 재시도, 실패 응답.
public sealed partial class CharacterRepository
{
    private async Task<CharacterServiceResponse<T>?> ReceiptAsync<T>(DbConnection c, DbTransaction t, string id, string operation,
        string hash, CancellationToken token)
    {
        await using var cmd = Command(c, t, "SELECT Operation,PayloadHash,ResponseJson FROM OperationReceipt WHERE RequestId=@id");
        Add(cmd, "@id", id);

        await using var reader = await cmd.ExecuteReaderAsync(token);
        if (!await reader.ReadAsync(token))
        {
            return null;
        }

        if (reader.GetString(0) != operation || reader.GetString(1) != hash)
        {
            return Fail<T>(CharacterServiceResult.RequestConflict, 29, id);
        }

        return JsonSerializer.Deserialize<CharacterServiceResponse<T>>(reader.GetString(2));
    }

    /// <summary>같은 RequestId를 다른 요청이 먼저 예약했으면 false다. 재시도가 그 요청이 남긴 영수증을 그대로 재생한다.</summary>
    private async Task<bool> ReserveReceiptAsync(DbConnection c, DbTransaction t, string id, string operation, string hash,
        CancellationToken token)
    {
        try
        {
            await ExecuteAsync(c, t, "INSERT INTO OperationReceipt (RequestId,Operation,PayloadHash,ResponseJson,CompletedAtUnixMs)"
                + " VALUES (@id,@operation,@hash,'',0)", token,
                ("@id", id), ("@operation", operation), ("@hash", hash));
            return true;
        }
        catch (Exception exception) when (dialect.Classify(exception) == DatabaseErrorKind.DuplicateKey)
        {
            _logger.LogWarning(exception,
                "[CharacterRepository.ReserveReceipt] Same RequestId is already in progress. Operation: {Operation} RequestId: {RequestId}",
                operation, id);
            return false;
        }
    }

    private async Task CompleteReceiptAsync<T>(DbConnection c, DbTransaction t, string id, CharacterServiceResponse<T> response,
        CancellationToken token)
    {
        await ExecuteAsync(c, t, "UPDATE OperationReceipt SET ResponseJson=@json,CompletedAtUnixMs=@time WHERE RequestId=@id", token,
            ("@id", id), ("@json", JsonSerializer.Serialize(response)), ("@time", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()));
    }

    private DbCommand Command(DbConnection c, DbTransaction? t, string sql)
    {
        var cmd = c.CreateCommand();
        cmd.Transaction = t;
        cmd.CommandText = SqlIdentifierQuoter.Quote(sql, dialect, SqlIdentifiers);
        return cmd;
    }

    private async Task<int> ExecuteAsync(DbConnection c, DbTransaction? t, string sql, CancellationToken token,
        params (string, object)[] ps)
    {
        await using var cmd = Command(c, t, sql);
        foreach (var p in ps)
        {
            Add(cmd, p.Item1, p.Item2);
        }

        return await cmd.ExecuteNonQueryAsync(token);
    }

    private async Task<object?> ScalarAsync(DbConnection c, DbTransaction? t, string sql, CancellationToken token,
        params (string, object)[] ps)
    {
        await using var cmd = Command(c, t, sql);
        foreach (var p in ps)
        {
            Add(cmd, p.Item1, p.Item2);
        }

        return await cmd.ExecuteScalarAsync(token);
    }

    private static void Add(DbCommand c, string name, object value)
    {
        var p = c.CreateParameter();
        p.ParameterName = name;
        p.Value = value;
        c.Parameters.Add(p);
    }

    private async Task<CharacterServiceResponse<T>> RetryDatabaseFailureAsync<T>(Func<Task<CharacterServiceResponse<T>>> action,
        CancellationToken token)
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
    private CharacterServiceResponse<T> FailFromDatabase<T>(Exception exception, string operation, int error = 0, string id = "")
    {
        var kind = dialect.Classify(exception);
        _metrics.DatabaseError(RepositoryName, kind);
        if (LogThrottle.Shared.TryPass($"db:CharacterRepository:{operation}:{kind}", out var suppressed))
        {
            _logger.LogError(exception,
                "[CharacterRepository.{Operation}] Database exception. Kind: {Kind} RequestId: {RequestId} Suppressed: {Suppressed}",
                operation, kind, id, suppressed);
        }

        return Fail<T>(
            kind == DatabaseErrorKind.DuplicateKey ? CharacterServiceResult.RequestConflict : CharacterServiceResult.DatabaseFailure,
            error, id);
    }

    private static CharacterServiceResponse<T> Ok<T>(T data, string requestId = "")
        => new() { Result = 0, Data = data, RequestId = requestId };

    private static CharacterServiceResponse<T> Fail<T>(CharacterServiceResult result, int error = 0, string id = "")
        => new() { Result = (int)result, CharacterErrorCode = error, RequestId = id };

    private static bool ValidRequestId(string id) => Guid.TryParseExact(id, "N", out _);

    private static bool ValidOwner(string id) => !string.IsNullOrWhiteSpace(id) && id.Length <= 96;

    private static string Hash<T>(T value)
        => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(value)))).ToLowerInvariant();
}
