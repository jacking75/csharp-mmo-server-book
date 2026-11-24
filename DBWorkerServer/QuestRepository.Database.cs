using System.Data.Common;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

using SharedObservability;
using SharedPersistence;
using SharedProtocol;

namespace DBWorkerServer;

// ---- 공통 실행기 ----------------------------------------------------------------------------
public sealed partial class QuestRepository
{
    private async Task<CharacterServiceResponse<T>?> ReceiptAsync<T>(DbConnection c, DbTransaction t, string id, string operation,
        string hash, CancellationToken token)
    {
        await using var command = Command(c, t, "SELECT Operation,PayloadHash,ResponseJson FROM OperationReceipt WHERE RequestId=@id");
        Add(command, "@id", id);

        await using var reader = await command.ExecuteReaderAsync(token);
        if (!await reader.ReadAsync(token))
        {
            return null;
        }

        if (reader.GetString(0) != operation || reader.GetString(1) != hash)
        {
            return Fail<T>(QuestResult.RequestConflict, id);
        }

        return JsonSerializer.Deserialize<CharacterServiceResponse<T>>(reader.GetString(2));
    }

    private async Task<bool> ReserveReceiptAsync(DbConnection c, DbTransaction t, string id, string operation, string hash,
        CancellationToken token)
    {
        try
        {
            await ExecuteAsync(c, t, "INSERT INTO OperationReceipt (RequestId,Operation,PayloadHash,ResponseJson,CompletedAtUnixMs)"
                + " VALUES (@id,@operation,@hash,@empty,0)", token,
                ("@id", id), ("@operation", operation), ("@hash", hash), ("@empty", string.Empty));
            return true;
        }
        catch (Exception exception) when (dialect.Classify(exception) == DatabaseErrorKind.DuplicateKey)
        {
            _logger.LogWarning(exception, "[QuestRepository.ReserveReceipt] Same CommandId is already in progress.");
            return false;
        }
    }

    private Task CompleteReceiptAsync<T>(DbConnection c, DbTransaction t, string id, CharacterServiceResponse<T> response,
        CancellationToken token)
        => ExecuteAsync(c, t, "UPDATE OperationReceipt SET ResponseJson=@json,CompletedAtUnixMs=@time WHERE RequestId=@id", token,
            ("@id", id), ("@json", JsonSerializer.Serialize(response)), ("@time", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()));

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

    private async Task<CharacterServiceResponse<T>> RetryDatabaseFailureAsync<T>(Func<Task<CharacterServiceResponse<T>>> action,
        CancellationToken token)
    {
        CharacterServiceResponse<T>? last = null;
        for (var attempt = 1; attempt <= 3; attempt++)
        {
            token.ThrowIfCancellationRequested();
            last = await action();
            if (last.Result != (int)QuestResult.Unavailable || attempt == 3)
            {
                return last;
            }

            _metrics.TransactionRetried(RepositoryName);
            await Task.Delay(TimeSpan.FromMilliseconds(20 * (1 << (attempt - 1)) + Random.Shared.Next(0, 20)), token);
        }

        return last!;
    }

    private CharacterServiceResponse<T> FailFromDatabase<T>(Exception exception, string operation, string id = "")
    {
        var kind = dialect.Classify(exception);
        _metrics.DatabaseError(RepositoryName, kind);
        if (LogThrottle.Shared.TryPass($"db:QuestRepository:{operation}:{kind}", out var suppressed))
        {
            _logger.LogError(exception,
                "[QuestRepository.{Operation}] Database exception. Kind: {Kind} CommandId: {CommandId} Suppressed: {Suppressed}",
                operation, kind, id, suppressed);
        }

        return Fail<T>(QuestResult.Unavailable, id);
    }

    private static CharacterServiceResponse<T> Ok<T>(T data, string commandId = "")
        => new() { Result = 0, Data = data, RequestId = commandId };

    private static CharacterServiceResponse<T> Fail<T>(QuestResult result, string id = "")
        => new() { Result = (int)result, RequestId = id };

    private static bool ValidCommand(QuestCommandRequestData request)
        => ValidId(request.CommandId) && request.CharacterId > 0 && request.QuestId > 0
            && ValidOwner(request.OwnerId) && request.OwnerEpoch > 0;

    private static bool ValidId(string id) => Guid.TryParseExact(id, "N", out _);

    private static bool ValidOwner(string id) => !string.IsNullOrWhiteSpace(id) && id.Length <= 96;

    private static string Hash<T>(T value)
        => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(value)))).ToLowerInvariant();
}
