using System.Data.Common;

using SharedPersistence;
using SharedProtocol;

namespace DBWorkerServer;

/// <summary>
/// 사람답지 않은 조작의 관찰 기록을 Log DB 에 쌓는다.
///
/// <b>Game DB 가 아니라 Log DB 인 이유</b>는 감사 로그와 같다 — 이 기록은 게임 트랜잭션과 함께
/// 롤백되면 안 되고, 보존 기간이 게임 자료와 다르다. 그리고 이 표를 읽고 결정을 내리는 쪽은
/// 게임 서버가 아니라 운영 API(LoginServer)다.
///
/// 같은 캐릭터의 같은 신호는 <b>한 줄</b>이다. 새 줄을 쌓으면 검토 목록이 같은 이야기로 가득 차
/// 목록으로서 쓸모가 없어진다. 대신 횟수와 마지막 시각을 민다 — "몇 번이나, 언제까지"가 검토의 재료다.
///
/// 이미 검토를 마친 줄(dismissed·sanctioned)에 같은 신호가 다시 오면 <b>다시 pending 으로 되돌린다.</b>
/// 한 번 넘겼다고 영원히 안 보이면, 그 뒤에 정말 나빠진 계정을 놓친다.
/// </summary>
public sealed class AnomalyRepository(IRelationalConnectionFactory connections, IDatabaseDialect dialect, ILogger<AnomalyRepository> logger)
{
    private static readonly string[] SqlIdentifiers =
    [
        "AnomalyReport", "FirstSeenAtUnixMs", "LastSeenAtUnixMs", "ReviewedAtUnixMs", "Occurrences",
        "CharacterId", "ReviewedBy", "ReviewNote", "AccountId", "ReportId", "WorldId", "Status", "Kind",
    ];

    public async Task<bool> ReportAsync(AnomalyReportRequest request, CancellationToken token)
    {
        if (request.WorldId <= 0 || request.CharacterId <= 0 || string.IsNullOrWhiteSpace(request.Kind) || request.Kind.Length > 32)
        {
            return false;
        }

        for (var attempt = 1; attempt <= 3; attempt++)
        {
            if (await ReportAttemptAsync(request, token))
            {
                return true;
            }

            if (attempt < 3)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(20 * attempt), token);
            }
        }

        return false;
    }

    private async Task<bool> ReportAttemptAsync(AnomalyReportRequest request, CancellationToken token)
    {
        try
        {
            var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            using var writeLease = await DatabaseWriteGate.EnterAsync(dialect.Provider, token);
            await using var connection = await connections.OpenAsync("Log", token);
            await using var transaction = await dialect.BeginWriteTransactionAsync(connection, token);

            var updated = await ExecuteAsync(connection, transaction, token,
                """
                UPDATE AnomalyReport
                   SET Occurrences = Occurrences + 1, LastSeenAtUnixMs = @now, Status = 'pending'
                 WHERE WorldId = @world AND CharacterId = @character AND Kind = @kind
                """,
                ("@now", now), ("@world", request.WorldId), ("@character", request.CharacterId), ("@kind", request.Kind));

            if (updated == 0)
            {
                try
                {
                    await ExecuteAsync(connection, transaction, token,
                        """
                        INSERT INTO AnomalyReport (WorldId, AccountId, CharacterId, Kind, Occurrences, FirstSeenAtUnixMs, LastSeenAtUnixMs, Status)
                        VALUES (@world, @account, @character, @kind, 1, @now, @now, 'pending')
                        """,
                        ("@now", now), ("@world", request.WorldId), ("@account", request.AccountId),
                        ("@character", request.CharacterId), ("@kind", request.Kind));
                }
                catch (Exception exception) when (dialect.Classify(exception) == DatabaseErrorKind.DuplicateKey)
                {
                    // 다른 writer가 같은 키를 먼저 INSERT했다. PostgreSQL은 오류 뒤 트랜잭션을
                    // 재사용할 수 없으므로 되돌린 다음 새 트랜잭션에서 누적한다.
                    await transaction.RollbackAsync(token);
                    return await IncrementInNewTransactionAsync(connection, request, now, token);
                }
            }

            await transaction.CommitAsync(token);
            return true;
        }
        catch (Exception exception) when (exception is DbException or InvalidOperationException)
        {
            // 관찰 기록을 남기지 못해도 게임은 돈다. 조용히 사라지지 않게 로그로는 반드시 남긴다.
            logger.LogWarning(exception, "Anomaly report failed. World={WorldId} Character={CharacterId} Kind={Kind}",
                request.WorldId, request.CharacterId, request.Kind);
            return false;
        }
    }

    private async Task<bool> IncrementInNewTransactionAsync(DbConnection connection, AnomalyReportRequest request, long now,
        CancellationToken token)
    {
        await using var retryTransaction = await dialect.BeginWriteTransactionAsync(connection, token);
        var retried = await ExecuteAsync(connection, retryTransaction, token,
            """
            UPDATE AnomalyReport
               SET Occurrences = Occurrences + 1, LastSeenAtUnixMs = @now, Status = 'pending'
             WHERE WorldId = @world AND CharacterId = @character AND Kind = @kind
            """,
            ("@now", now), ("@world", request.WorldId), ("@character", request.CharacterId), ("@kind", request.Kind));
        await retryTransaction.CommitAsync(token);
        return retried == 1;
    }

    private async Task<int> ExecuteAsync(DbConnection connection, DbTransaction transaction, CancellationToken token,
        string sql, params (string Name, object Value)[] parameters)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = SqlIdentifierQuoter.Quote(sql, dialect, SqlIdentifiers);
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
