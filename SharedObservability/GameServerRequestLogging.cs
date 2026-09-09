using Microsoft.AspNetCore.Builder;

using Serilog;
using Serilog.Events;

namespace SharedObservability;

public static class GameServerRequestLogging
{
    // 받은 요청마다 한 줄을 남긴다. 이 줄이 있어야 상관 ID(=TraceId)로 서버 간 로그를 이어붙일 수 있다.
    // 주기적으로 도는 내부 호출과 관측 경로는 그대로 두면 로그를 뒤덮으므로 그 경로만 Debug로 낮춘다.
    public static IApplicationBuilder UseGameServerRequestLogging(this IApplicationBuilder app, params string[] highFrequencyPaths)
        => app.UseSerilogRequestLogging(logging => logging.GetLevel = (context, _, failure) =>
            failure is not null || context.Response.StatusCode >= 500 ? LogEventLevel.Error
            : context.Request.Path.StartsWithSegments(GameServerHealthChecks.PathPrefix)
                || context.Request.Path.StartsWithSegments(GameServerMetrics.ScrapePath)
                || highFrequencyPaths.Any(path => context.Request.Path.StartsWithSegments(path)) ? LogEventLevel.Debug
            : LogEventLevel.Information);
}
