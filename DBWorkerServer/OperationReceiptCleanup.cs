using System.Data.Common;

using SharedPersistence;

namespace DBWorkerServer;

/// <summary>
/// 멱등 영수증(<c>OperationReceipt</c>)을 보관 기간이 지나면 지운다.
///
/// <b>보관 기간을 왜 두는가.</b> 영수증의 첫 번째 일은 "같은 요청이 두 번 반영되지 않게" 하는 것이고,
/// 그 일에 필요한 시간은 몇 초다 — 클라이언트가 재시도하는 동안뿐이다. 두 번째 일은 "그 요청이
/// 정말 반영됐는가"에 답하는 것이고, 그것을 묻는 쪽은 정산과 고객 지원이다. 그래서 보관 기간은
/// <b>기술이 아니라 정책이 정한다.</b>
///
/// <b>왜 14일인가.</b> 문의가 들어와 담당자가 확인하기까지 걸리는 시간을 두 주로 잡았다.
/// 이 값은 <c>DBWorker:OperationReceiptRetentionDays</c> 로 바꾼다 — 정책이 바뀌면 재배포 없이 바꿔야 한다.
/// 0 이하로 두면 지우지 않는다(예전 동작).
///
/// <b>어떻게 지우는가.</b> 한 번에 다 지우면 그 트랜잭션이 표를 오래 붙잡아 게임 요청이 함께 밀린다.
/// 그래서 한 시간에 한 번, 정해진 크기로 나눠 지운다. 지울 것이 남아 있어도 한 회차 상한에서 멈춘다 —
/// 밀린 것은 다음 회차가 이어서 지운다.
/// </summary>
public sealed class OperationReceiptCleanup(
    IRelationalConnectionFactory connections,
    IDatabaseDialect dialect,
    DbWorkerOptions options,
    TimeProvider time,
    ILogger<OperationReceiptCleanup> logger) : BackgroundService
{
    /// <summary>한 번의 DELETE 가 지우는 줄 수. 잠금을 오래 쥐지 않을 만큼 작게 잡는다.</summary>
    private const int BatchSize = 2000;

    /// <summary>한 회차가 지우는 줄 수의 상한. 넘치면 다음 회차로 넘긴다.</summary>
    private const int MaxRowsPerRun = 100_000;

    private static readonly string[] SqlIdentifiers = ["OperationReceipt", "RequestId", "CompletedAtUnixMs"];

    /// <summary>
    /// 파생 표로 한 겹 감싼 이유는 MySQL 때문이다 — <c>IN (SELECT ... LIMIT n)</c> 을 그대로는 받지 않는다.
    /// 이 모양은 SQLite·MySQL·PostgreSQL 셋 다에서 같은 뜻으로 돈다.
    /// </summary>
    private const string DeleteBatchSql = """
        DELETE FROM OperationReceipt WHERE RequestId IN (
            SELECT RequestId FROM (
                SELECT RequestId FROM OperationReceipt WHERE CompletedAtUnixMs < @cutoff
                ORDER BY CompletedAtUnixMs LIMIT @batch
            ) AS expired)
        """;

    protected override async Task ExecuteAsync(CancellationToken token)
    {
        if (options.OperationReceiptRetentionDays <= 0)
        {
            logger.LogInformation("Operation receipt cleanup is off. Receipts are kept forever.");
            return;
        }

        var interval = TimeSpan.FromMinutes(Math.Clamp(options.OperationReceiptCleanupIntervalMinutes, 1, 24 * 60));
        using var timer = new PeriodicTimer(interval, time);

        // 기동 직후에 한 번 돌린다. 오래 꺼져 있던 월드가 다시 뜨면 그동안 쌓인 것부터 줄여야 한다.
        try
        {
            await PruneAsync(token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            return;
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "Initial operation receipt cleanup failed. World={WorldId}", options.WorldId);
        }

        try
        {
            while (await timer.WaitForNextTickAsync(token))
            {
                await PruneOnceAsync(token);
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private async Task PruneOnceAsync(CancellationToken token)
    {
        try
        {
            await PruneAsync(token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "Operation receipt cleanup iteration failed. World={WorldId}", options.WorldId);
        }
    }

    /// <summary>
    /// 지금 한 번 정리한다. 배경 루프가 주기마다 부르고, 검증도 같은 경로를 그대로 탄다 —
    /// 검증이 다른 길로 가면 "검증은 통과하는데 서버에서는 안 도는" 상태를 못 잡는다.
    /// </summary>
    public async Task PruneAsync(CancellationToken token)
    {
        var cutoff = time.GetUtcNow().AddDays(-options.OperationReceiptRetentionDays).ToUnixTimeMilliseconds();
        var removed = 0;
        try
        {
            await using var connection = await connections.OpenAsync("Game", token);
            while (removed < MaxRowsPerRun && !token.IsCancellationRequested)
            {
                var deleted = await DeleteBatchAsync(connection, cutoff, token);
                removed += deleted;
                if (deleted < BatchSize)
                {
                    break;
                }
            }
        }
        catch (Exception exception) when (exception is DbException or InvalidOperationException)
        {
            // 정리에 실패해도 게임은 돈다. 다음 회차가 다시 시도한다.
            logger.LogWarning(exception, "Operation receipt cleanup failed. World={WorldId}", options.WorldId);
            return;
        }

        if (removed > 0)
        {
            logger.LogInformation("Operation receipts pruned. World={WorldId} Removed={Removed} RetentionDays={RetentionDays}",
                options.WorldId, removed, options.OperationReceiptRetentionDays);
        }
    }

    private async Task<int> DeleteBatchAsync(DbConnection connection, long cutoff, CancellationToken token)
    {
        await using var transaction = await dialect.BeginWriteTransactionAsync(connection, token);
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = SqlIdentifierQuoter.Quote(DeleteBatchSql, dialect, SqlIdentifiers);
        Add(command, "@cutoff", cutoff);
        Add(command, "@batch", BatchSize);
        var deleted = await command.ExecuteNonQueryAsync(token);
        await transaction.CommitAsync(token);
        return deleted;
    }

    private static void Add(DbCommand command, string name, object value)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.Value = value;
        command.Parameters.Add(parameter);
    }
}
