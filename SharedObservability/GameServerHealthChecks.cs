using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Logging;

namespace SharedObservability;

/// <summary>
/// 6개 서버가 같은 방식으로 헬스체크를 붙인다. 두 경로의 뜻이 서로 다르다는 것이 이 파일의 전부다.
/// <para><c>/health/live</c> — 프로세스와 게임 루프가 살아 있는가. <b>의존성을 보지 않는다.</b>
/// 여기서 의존성 때문에 실패하면 오케스트레이터가 멀쩡한 프로세스를 죽인다.</para>
/// <para><c>/health/ready</c> — 손님을 받을 수 있는가. Redis·DBWorker·Field 링크·NPC lease 같은 의존성을 본다.</para>
/// </summary>
public static class GameServerHealthChecks
{
    public const string LivePath = "/health/live";
    public const string ReadyPath = "/health/ready";

    /// <summary>두 경로가 함께 쓰는 앞자리. 로그·추적에서 이 경로를 통째로 걸러 낼 때 쓴다.</summary>
    public const string PathPrefix = "/health";

    public const string LiveTag = "live";
    public const string ReadyTag = "ready";

    /// <summary>DI에서 꺼낸 서비스 하나로 판정하는 검사를 등록한다. 판정이 즉시 끝나는 경우다(상태 필드 읽기).</summary>
    public static IHealthChecksBuilder AddServiceCheck<TService>(this IHealthChecksBuilder builder, string name,
        Func<TService, bool> probe, params string[] tags) where TService : notnull
        => builder.AddServiceCheck<TService>(name, (service, _) => Task.FromResult(probe(service)), tags);

    /// <summary>DI에서 꺼낸 서비스 하나로 판정하는 검사를 등록한다. 판정에 왕복이 필요한 경우다(DB 접속, 의존 서버 호출).</summary>
    public static IHealthChecksBuilder AddServiceCheck<TService>(this IHealthChecksBuilder builder, string name,
        Func<TService, CancellationToken, Task<bool>> probe, params string[] tags) where TService : notnull
    {
        // 판정이 바뀐 순간만 로그로 남기려면 이전 판정을 기억해야 한다. 검사 객체는 실행마다 새로 만들어지므로
        // 기억하는 자리는 등록 때 한 번 만들어 둔 이 객체다.
        var transitions = new HealthTransitionLog(name);

        return builder.Add(new HealthCheckRegistration(name,
            services => new ServiceHealthCheck<TService>(
                services.GetRequiredService<TService>(),
                probe,
                transitions,
                services.GetRequiredService<ILoggerFactory>().CreateLogger("Health")),
            null,
            tags));
    }

    public static void MapGameServerHealthChecks(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapHealthChecks(LivePath, OptionsFor(LiveTag));
        endpoints.MapHealthChecks(ReadyPath, OptionsFor(ReadyTag));
    }

    // 태그가 붙은 검사만 그 경로에서 돈다. 등록된 검사가 하나도 없으면 "프로세스가 응답한다"가 그대로 판정이다.
    private static HealthCheckOptions OptionsFor(string tag) => new()
    {
        Predicate = registration => registration.Tags.Contains(tag),
        ResponseWriter = WriteReportAsync,
    };

    private static Task WriteReportAsync(HttpContext context, HealthReport report)
    {
        context.Response.ContentType = "application/json; charset=utf-8";
        // 어느 검사가 걸렸는지까지만 알린다. 설명과 예외 메시지에는 접속 문자열이 섞일 수 있어 내보내지 않는다.
        var checks = report.Entries.ToDictionary(entry => entry.Key, entry => entry.Value.Status.ToString());
        return context.Response.WriteAsJsonAsync(new HealthReportView(report.Status.ToString(), checks));
    }

    private sealed record HealthReportView(string Status, IReadOnlyDictionary<string, string> Checks);
}

// 서버마다 IHealthCheck 구현을 따로 만들지 않기 위한 어댑터. 판정식 한 줄만 서버가 갖는다.
internal sealed class ServiceHealthCheck<TService>(TService service, Func<TService, CancellationToken, Task<bool>> probe,
    HealthTransitionLog transitions, ILogger logger) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken token)
    {
        // 의존성이 죽어 있으면 예외가 정상 경로다. 준비되지 않았다고만 답하고 끝낸다.
        // 오케스트레이터가 초마다 부르므로 판정이 바뀐 순간에만 한 줄 남긴다(스택 없이 예외 형식만).
        try
        {
            var healthy = await probe(service, token);
            transitions.Record(healthy, null, logger);
            return healthy ? HealthCheckResult.Healthy() : HealthCheckResult.Unhealthy();
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            transitions.Record(false, exception, logger);
            return HealthCheckResult.Unhealthy(exception: exception);
        }
    }
}

/// <summary>검사 하나의 직전 판정을 기억해 바뀐 순간만 로그로 남긴다. 처음부터 정상이면 아무것도 남기지 않는다.</summary>
internal sealed class HealthTransitionLog(string check)
{
    private int _unhealthy;

    public void Record(bool healthy, Exception? exception, ILogger logger)
    {
        var wasUnhealthy = Interlocked.Exchange(ref _unhealthy, healthy ? 0 : 1) == 1;
        if (healthy == !wasUnhealthy)
        {
            return;
        }

        if (healthy)
        {
            logger.LogInformation("Health check recovered. Check={Check}", check);
        }
        else
        {
            logger.LogWarning("Health check failed. Check={Check} Error={Error}", check, exception?.GetType().Name ?? "False");
        }
    }
}
