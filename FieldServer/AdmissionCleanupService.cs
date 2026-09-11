using FieldServer.World;

namespace FieldServer;

public sealed class AdmissionCleanupService(FieldRuntime runtime, FieldOptions options, ILogger<AdmissionCleanupService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(options.CleanupIntervalSeconds));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try { await runtime.CleanExpiredAsync(stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { throw; }
            catch (Exception exception) { logger.LogError(exception, "Expired admission cleanup failed."); }
        }
    }
}
