using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using SharedObservability;
using Xunit;

namespace UnitTests;

/// <summary>
/// 배포 스크립트는 로그 문구가 아니라 프로세스 종료 코드로 "저장이 끝났는가"를 안다(33장).
/// 종료 코드는 프로세스 전역이라 이 클래스의 시험이 끝나면 반드시 0으로 되돌린다.
/// </summary>
public sealed class ServiceDrainFailureTests : IDisposable
{
    public ServiceDrainFailureTests() => Environment.ExitCode = 0;

    public void Dispose() => Environment.ExitCode = 0;

    [Fact]
    public async Task 마무리가_종료_시한에_잘리면_실패로_표시하고_종료_코드를_남긴다()
    {
        var state = new ServiceDrainState();
        var service = new ServiceDrainService(state, NullLogger<ServiceDrainService>.Instance,
            drain: token => Task.Delay(Timeout.Infinite, token));
        using var shutdownTimeout = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));

        await service.StoppingAsync(shutdownTimeout.Token);

        Assert.True(state.IsDraining);
        Assert.True(state.Failed);
        Assert.Equal(ServiceDrainService.DrainFailedExitCode, Environment.ExitCode);
    }

    [Fact]
    public async Task 마무리가_일부_저장_실패를_알리면_정상_종료여도_종료_코드가_실패다()
    {
        var state = new ServiceDrainState();
        var service = new ServiceDrainService(state, NullLogger<ServiceDrainService>.Instance,
            drain: _ =>
            {
                state.MarkFailed();
                return Task.CompletedTask;
            });

        await service.StoppingAsync(CancellationToken.None);

        Assert.Equal(ServiceDrainService.DrainFailedExitCode, Environment.ExitCode);
    }

    [Fact]
    public async Task 백그라운드_서비스가_예외로_끝나면_종료_코드를_3으로_남긴다()
    {
        await StopAfterBackgroundServiceFailedAsync();

        Assert.Equal(BackgroundFailureExitCodeService.BackgroundServiceFailedExitCode, Environment.ExitCode);
    }

    [Fact]
    public async Task 백그라운드_실패가_drain_실패_코드를_덮어쓰지_않는다()
    {
        Environment.ExitCode = ServiceDrainService.DrainFailedExitCode;

        await StopAfterBackgroundServiceFailedAsync();

        Assert.Equal(ServiceDrainService.DrainFailedExitCode, Environment.ExitCode);
    }

    private static async Task StopAfterBackgroundServiceFailedAsync()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IHostedService, ThrowingBackgroundService>();
        services.AddSingleton<IHostedService, BackgroundFailureExitCodeService>();

        await using var provider = services.BuildServiceProvider();
        var hosted = provider.GetServices<IHostedService>().ToArray();
        var thrower = hosted.OfType<ThrowingBackgroundService>().Single();

        await thrower.StartAsync(CancellationToken.None);
        await Task.WhenAny(thrower.ExecuteTask!, Task.Delay(TimeSpan.FromSeconds(5)));

        await hosted.OfType<BackgroundFailureExitCodeService>().Single().StoppingAsync(CancellationToken.None);
    }

    private sealed class ThrowingBackgroundService : BackgroundService
    {
        protected override Task ExecuteAsync(CancellationToken stoppingToken)
            => Task.FromException(new InvalidOperationException("test failure"));
    }
}
