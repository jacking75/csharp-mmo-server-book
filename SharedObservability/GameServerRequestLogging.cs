using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

using Serilog;
using Serilog.Events;

namespace SharedObservability;

public static class GameServerRequestLogging
{
    // 받은 요청마다 한 줄을 남긴다. 이 줄이 있어야 상관 ID(=TraceId)로 서버 간 로그를 이어붙일 수 있다.
    // 주기적으로 도는 내부 호출과 관측 경로는 그대로 두면 로그를 뒤덮으므로 그 경로만 Debug로 낮춘다.
    public static IApplicationBuilder UseGameServerRequestLogging(this IApplicationBuilder app, params string[] highFrequencyPaths)
        => app.UseSerilogRequestLogging(logging => logging.GetLevel =
            (context, _, failure) => ChooseLevel(context, failure, highFrequencyPaths));

    private static LogEventLevel ChooseLevel(HttpContext context, Exception? failure, string[] highFrequencyPaths)
    {
        // 준비 안 됨(503)은 오케스트레이터가 초마다 묻는 정상 응답이다. 매번 Error를 남기면 장애 때 로그가 부하가 된다.
        // 어느 검사가 걸렸는지는 판정이 바뀐 순간 한 번 남는다(GameServerHealthChecks의 HealthTransitionLog).
        if (context.Request.Path.StartsWithSegments(GameServerHealthChecks.PathPrefix) && failure is null)
        {
            return LogEventLevel.Debug;
        }

        if (failure is not null || context.Response.StatusCode >= 500)
        {
            return LogEventLevel.Error;
        }

        if (context.Request.Path.StartsWithSegments(GameServerMetrics.ScrapePath)
            || highFrequencyPaths.Any(path => context.Request.Path.StartsWithSegments(path)))
        {
            return LogEventLevel.Debug;
        }

        return LogEventLevel.Information;
    }
}
