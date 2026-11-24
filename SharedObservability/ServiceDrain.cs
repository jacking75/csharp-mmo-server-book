using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using SharedProtocol;

namespace SharedObservability;

/// <summary>
/// 이 프로세스가 종료를 시작했는가. 종료의 첫 동작은 "손님을 더 받지 않는다"이고,
/// 그 사실을 바깥에 알리는 수단이 readiness다. 그래서 이 값 하나가 readiness와 입장 거절 양쪽의 근거가 된다.
/// </summary>
public sealed class ServiceDrainState
{
    private int _draining;

    public bool IsDraining => Volatile.Read(ref _draining) != 0;

    /// <summary>처음 호출한 쪽에만 true를 준다. 종료 절차를 두 번 돌리지 않기 위한 것이다.</summary>
    public bool BeginDrain() => Interlocked.Exchange(ref _draining, 1) == 0;

    private int _failed;

    /// <summary>마무리 작업이 끝났지만 일부를 저장하지 못했는가. 프로세스 종료 코드로 배포 도구에 전해진다.</summary>
    public bool Failed => Volatile.Read(ref _failed) != 0;

    public void MarkFailed() => Volatile.Write(ref _failed, 1);
}

/// <summary>
/// 종료를 알리고 마무리 작업을 돌린다.
///
/// 마무리는 <see cref="IHostedLifecycleService.StoppingAsync"/> 에서 한다. 호스트는 어떤 서비스의 <c>StopAsync</c> 도 부르기 전에
/// 모든 서비스의 <c>StoppingAsync</c> 를 먼저 부른다. 웹 서버(Kestrel)도 게임 루프·DB 큐도 아직 살아 있으므로,
/// drain 내내 liveness 는 200, readiness 는 503 으로 응답하고 마무리 작업은 DB 큐를 쓸 수 있다.
/// (<c>StopAsync</c> 에서 하면 웹 서버가 먼저 닫혀 오케스트레이터가 마무리 중인 프로세스를 죽은 것으로 읽을 수 있다.)
///
/// 마무리가 실패하거나 시한에 잘리면 프로세스 종료 코드를 <see cref="DrainFailedExitCode"/> 로 남긴다 —
/// 배포 스크립트는 로그 문구가 아니라 이 코드로 "저장이 끝났는가"를 안다.
/// </summary>
/// <param name="readinessGrace">
/// readiness를 false로 바꾼 뒤 마무리 작업을 시작하기까지 기다리는 시간. 앞단(오케스트레이터·로드밸런서)이
/// "이 인스턴스는 빼자"를 알아차릴 틈이다. 0이면 기다리지 않는다.
/// </param>
public sealed class ServiceDrainService(
    ServiceDrainState state,
    ILogger<ServiceDrainService> logger,
    Func<CancellationToken, Task>? drain = null,
    TimeSpan readinessGrace = default) : IHostedService, IHostedLifecycleService
{
    /// <summary>마무리 작업이 실패했거나 시한에 잘렸을 때의 프로세스 종료 코드. 0은 정상, 1은 처리되지 않은 예외다.</summary>
    public const int DrainFailedExitCode = 2;

    public Task StartAsync(CancellationToken token) => Task.CompletedTask;
    public Task StartingAsync(CancellationToken token) => Task.CompletedTask;
    public Task StartedAsync(CancellationToken token) => Task.CompletedTask;
    public Task StoppedAsync(CancellationToken token) => Task.CompletedTask;

    public Task StopAsync(CancellationToken token) => Task.CompletedTask;

    public async Task StoppingAsync(CancellationToken token)
    {
        if (!state.BeginDrain())
        {
            return;
        }

        logger.LogInformation("Drain started. ReadinessGraceMs={ReadinessGraceMs}", (int)readinessGrace.TotalMilliseconds);

        try
        {
            if (readinessGrace > TimeSpan.Zero)
            {
                await Task.Delay(readinessGrace, token);
            }

            if (drain is not null)
            {
                await drain(token);
            }

            logger.LogInformation("Drain finished. Failed={Failed}", state.Failed);
        }
        catch (OperationCanceledException)
        {
            // 종료 시한을 넘겼다. 남은 상태가 저장되지 않았을 수 있으므로 조용히 지나가지 않는다.
            logger.LogError("Drain was cut short by the shutdown timeout. Some state may not have been saved.");
            state.MarkFailed();
        }

        if (state.Failed)
        {
            Environment.ExitCode = DrainFailedExitCode;
        }
    }
}

/// <summary>
/// 백그라운드 서비스가 예외로 끝나 호스트가 멈췄다면 프로세스 종료 코드를 <see cref="BackgroundServiceFailedExitCode"/> 로 남긴다.
/// .NET 기본 동작은 호스트를 멈추기만 하고 종료 코드는 0이라, "비정상 종료일 때만 재시작"하는 오케스트레이터가 되살리지 못한다.
/// 이미 다른 실패 코드(drain 실패)가 있으면 덮어쓰지 않는다.
/// </summary>
public sealed class BackgroundFailureExitCodeService(IServiceProvider provider, ILogger<BackgroundFailureExitCodeService> logger)
    : IHostedService, IHostedLifecycleService
{
    /// <summary>백그라운드 서비스가 처리되지 않은 예외로 끝났을 때의 프로세스 종료 코드.</summary>
    public const int BackgroundServiceFailedExitCode = 3;

    public Task StartAsync(CancellationToken token) => Task.CompletedTask;
    public Task StartingAsync(CancellationToken token) => Task.CompletedTask;
    public Task StartedAsync(CancellationToken token) => Task.CompletedTask;
    public Task StoppedAsync(CancellationToken token) => Task.CompletedTask;
    public Task StopAsync(CancellationToken token) => Task.CompletedTask;

    public Task StoppingAsync(CancellationToken token)
    {
        // 생성자에서 IEnumerable<IHostedService>를 받으면 자기 자신을 포함해 순환 의존이 된다. 종료 시점에 꺼낸다.
        var failed = provider.GetServices<IHostedService>()
            .OfType<BackgroundService>()
            .Where(service => service.ExecuteTask is { IsFaulted: true })
            .ToArray();
        if (failed.Length == 0)
        {
            return Task.CompletedTask;
        }

        logger.LogCritical("Background service failed. Service={Services}",
            string.Join(',', failed.Select(service => service.GetType().Name)));

        if (Environment.ExitCode == 0)
        {
            Environment.ExitCode = BackgroundServiceFailedExitCode;
        }

        return Task.CompletedTask;
    }
}

public static class ServiceDrainExtensions
{
    /// <summary>
    /// 정상 종료를 밖에서 시작시키는 경로.
    ///
    /// Windows에는 밖에서 프로세스에 SIGTERM을 보내는 방법이 없다. <c>Stop-Process</c>는 곧바로 죽이므로
    /// drain이 아예 돌지 않는다. 그래서 배포 스크립트가 부를 수 있는 종료 경로를 하나 연다 —
    /// 컨테이너 환경의 preStop 훅이 하는 일과 같다. 내부 키를 요구하고, 서비스 포트는 루프백에만 열린다.
    /// </summary>
    public const string ShutdownPath = "/internal/shutdown";

    /// <summary>drain 상태를 DI에 넣고, readiness가 그것을 보게 한다. 여섯 서버가 모두 같은 방식으로 붙인다.</summary>
    public static IServiceCollection AddServiceDrain(this IServiceCollection services)
    {
        services.AddSingleton<ServiceDrainState>();
        return services;
    }

    /// <summary>종료가 시작되면 readiness가 즉시 실패한다. liveness는 건드리지 않는다 — 프로세스는 아직 정상이다(웹 서버가 drain 동안 열려 있어 실제로 그렇게 응답한다).</summary>
    public static IHealthChecksBuilder AddDrainCheck(this IHealthChecksBuilder builder)
        => builder.AddServiceCheck<ServiceDrainState>("not-draining", state => !state.IsDraining, GameServerHealthChecks.ReadyTag);

    /// <summary>
    /// 마무리 작업을 등록한다. 마무리는 <c>StoppingAsync</c> 에서 돌므로 등록 순서와 무관하게 웹 서버·게임 루프가 닫히기 전에 끝난다.
    /// </summary>
    public static IServiceCollection AddServiceDrainHandler(this IServiceCollection services,
        Func<IServiceProvider, Func<CancellationToken, Task>>? drain = null, TimeSpan readinessGrace = default)
    {
        services.AddSingleton<IHostedService, BackgroundFailureExitCodeService>();

        return services.AddSingleton<IHostedService>(host => new ServiceDrainService(
            host.GetRequiredService<ServiceDrainState>(),
            host.GetRequiredService<ILogger<ServiceDrainService>>(),
            drain?.Invoke(host),
            readinessGrace));
    }

    /// <summary>
    /// 배포 도구가 정상 종료를 시작하는 공통 내부 엔드포인트다.
    /// 응답을 먼저 보낸 뒤 종료해야 호출자가 요청 수락 여부를 알 수 있다.
    /// 운영자(ops) 키만 받는다 — 서버끼리 쓰는 키로 서로를 내릴 수 있으면 키 하나의 유출이 전체 정지로 번진다.
    /// </summary>
    public static IEndpointConventionBuilder MapServiceShutdown(this IEndpointRouteBuilder endpoints, InternalKeyRing acceptedKeys)
        => endpoints.MapPost(ShutdownPath, async (HttpContext context, IHostApplicationLifetime lifetime) =>
        {
            string caller = context.Request.Headers[InternalSecurity.CallerHeader].ToString();
            if (caller != InternalSecurity.OperatorRole
                || !acceptedKeys.Matches(caller, context.Request.Headers[InternalSecurity.KeyHeader]))
            {
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                await context.Response.CompleteAsync();
                return;
            }

            // 호출자가 종료 요청 수락을 확실히 받은 뒤 호스트를 멈춘다.
            context.Response.StatusCode = StatusCodes.Status200OK;
            await context.Response.WriteAsJsonAsync(new { result = 0 });
            await context.Response.CompleteAsync();
            lifetime.StopApplication();
        });
}
