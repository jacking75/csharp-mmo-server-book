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
}

/// <summary>
/// 종료를 알리고 마무리 작업을 돌린다.
///
/// 호스트는 <see cref="IHostedService"/>를 <b>등록 역순</b>으로 멈춘다. 그래서 이 서비스를 가장 마지막에 등록하면
/// 가장 먼저 멈추고, 그 시점에는 게임 루프·DB 큐·네트워크가 아직 살아 있다 — 마무리 작업이 돌 수 있는 유일한 자리다.
/// </summary>
/// <param name="readinessGrace">
/// readiness를 false로 바꾼 뒤 마무리 작업을 시작하기까지 기다리는 시간. 앞단(오케스트레이터·로드밸런서)이
/// "이 인스턴스는 빼자"를 알아차릴 틈이다. 0이면 기다리지 않는다.
/// </param>
public sealed class ServiceDrainService(
    ServiceDrainState state,
    ILogger<ServiceDrainService> logger,
    Func<CancellationToken, Task>? drain = null,
    TimeSpan readinessGrace = default) : IHostedService
{
    public Task StartAsync(CancellationToken token) => Task.CompletedTask;

    public async Task StopAsync(CancellationToken token)
    {
        if (!state.BeginDrain()) return;
        logger.LogInformation("Drain started. ReadinessGraceMs={ReadinessGraceMs}", (int)readinessGrace.TotalMilliseconds);
        try
        {
            if (readinessGrace > TimeSpan.Zero) await Task.Delay(readinessGrace, token);
            if (drain is not null) await drain(token);
            logger.LogInformation("Drain finished.");
        }
        catch (OperationCanceledException)
        {
            // 종료 시한을 넘겼다. 남은 상태가 저장되지 않았을 수 있으므로 조용히 지나가지 않는다.
            logger.LogError("Drain was cut short by the shutdown timeout. Some state may not have been saved.");
        }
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

    /// <summary>종료가 시작되면 readiness가 즉시 실패한다. liveness는 건드리지 않는다 — 프로세스는 아직 정상이다.</summary>
    public static IHealthChecksBuilder AddDrainCheck(this IHealthChecksBuilder builder)
        => builder.AddServiceCheck<ServiceDrainState>("not-draining", state => !state.IsDraining, GameServerHealthChecks.ReadyTag);

    /// <summary>
    /// 마무리 작업을 등록한다. <b>다른 HostedService보다 뒤에 불러야</b> 가장 먼저 멈춘다.
    /// </summary>
    public static IServiceCollection AddServiceDrainHandler(this IServiceCollection services,
        Func<IServiceProvider, Func<CancellationToken, Task>>? drain = null, TimeSpan readinessGrace = default)
        => services.AddSingleton<IHostedService>(host => new ServiceDrainService(
            host.GetRequiredService<ServiceDrainState>(),
            host.GetRequiredService<ILogger<ServiceDrainService>>(),
            drain?.Invoke(host),
            readinessGrace));

    /// <summary>
    /// 배포 도구가 정상 종료를 시작하는 공통 내부 엔드포인트다.
    /// 응답을 먼저 보낸 뒤 종료해야 호출자가 요청 수락 여부를 알 수 있다.
    /// 운영자(ops) 키만 받는다 — 서버끼리 쓰는 키로 서로를 내릴 수 있으면 키 하나의 유출이 전체 정지로 번진다.
    /// </summary>
    public static IEndpointConventionBuilder MapServiceShutdown(this IEndpointRouteBuilder endpoints, InternalKeyRing acceptedKeys)
        => endpoints.MapPost(ShutdownPath, async (HttpContext context, IHostApplicationLifetime lifetime) =>
        {
            string caller = context.Request.Headers[InternalSecurity.CallerHeader].ToString();
            if (caller != InternalSecurity.OperatorRole || !acceptedKeys.Matches(caller, context.Request.Headers[InternalSecurity.KeyHeader]))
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
