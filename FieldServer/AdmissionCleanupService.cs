namespace FieldServer;

public sealed class AdmissionCleanupService(AdmissionRegistry registry, FieldOptions options) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(options.CleanupIntervalSeconds));
        while (await timer.WaitForNextTickAsync(stoppingToken)) registry.RemoveExpired();
    }
}
