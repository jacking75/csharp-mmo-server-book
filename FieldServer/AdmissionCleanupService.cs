using FieldServer.World;

namespace FieldServer;

public sealed class AdmissionCleanupService(FieldRuntime runtime, FieldOptions options) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(options.CleanupIntervalSeconds));
        while (await timer.WaitForNextTickAsync(stoppingToken)) await runtime.CleanExpiredAsync(stoppingToken);
    }
}
