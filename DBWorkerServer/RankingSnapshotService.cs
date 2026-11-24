namespace DBWorkerServer;

/// <summary>
/// 주기마다 랭킹 사본을 뜬다. 실시간 순위가 계속 흔들리는 것을 막는 것이 목적이다.
/// </summary>
public sealed class RankingSnapshotService(RankingService ranking, ILogger<RankingSnapshotService> logger) : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(5);

    protected override async Task ExecuteAsync(CancellationToken token)
    {
        using var timer = new PeriodicTimer(Interval);
        while (!token.IsCancellationRequested)
        {
            try
            {
                await timer.WaitForNextTickAsync(token);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            try
            {
                await ranking.TakeSnapshotAsync(token);
                logger.LogDebug("Ranking snapshot taken.");
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception)
            {
                logger.LogError(exception, "Ranking snapshot failed.");
            }
        }
    }
}
