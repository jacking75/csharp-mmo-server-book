using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

namespace SharedObservability;

/// <summary>
/// 6개 서버가 같은 방식으로 분산 추적을 붙인다.
/// 서버 간 <c>traceparent</c> 전파와 서버·클라이언트 span은 ASP.NET Core·HttpClient 기본 계측이 만든다. 직접 만들지 않는다.
/// 서버가 직접 만드는 span은 기본 계측이 닿지 않는 자리(Gateway의 TCP 진입)뿐이다.
/// </summary>
public static class GameServerTracing
{
    // OTLP 수집기 주소를 정하는 표준 환경 변수. 값이 있을 때만 내보낸다.
    private const string OtlpEndpointVariable = "OTEL_EXPORTER_OTLP_ENDPOINT";

    // 관측 경로는 Prometheus와 오케스트레이터가 주기적으로 긁는다. 추적할 요청이 아니다.
    private static readonly string[] ObservabilityPaths = [GameServerMetrics.ScrapePath, GameServerHealthChecks.PathPrefix];

    /// <param name="activitySourceNames">서버가 직접 만드는 span의 원본 이름과, 켜 두면 span을 주는 라이브러리 이름.</param>
    /// <param name="periodicPaths">
    /// 틱에 맞춰 주기적으로 오가는 경로. 요청-응답이 아니라 표본 비용만 늘리므로 들어오는 쪽·나가는 쪽 모두에서 제외한다.
    /// </param>
    public static void AddGameServerTracing(this IHostApplicationBuilder builder, string serviceName,
        string[] activitySourceNames, params string[] periodicPaths)
    {
        string[] excludedPaths = [.. ObservabilityPaths, .. periodicPaths];

        builder.Services.AddOpenTelemetry()
            // 서비스 이름이 Jaeger의 Service 목록이 된다. 어느 프로세스의 span인지 구분하는 근거다.
            .ConfigureResource(resource => resource.AddService(serviceName))
            .WithTracing(tracing =>
            {
                tracing
                    .AddSource(activitySourceNames)
                    // 요청이 없는 배경 일감(게임 로그 전송·표 읽기)의 상관 ID. BackgroundActivity 참고.
                    .AddSource(BackgroundActivity.SourceName)
                    .AddAspNetCoreInstrumentation(options =>
                        options.Filter = context => !IsExcluded(excludedPaths, context.Request.Path.Value))
                    .AddHttpClientInstrumentation(options =>
                        options.FilterHttpRequestMessage =
                            request => !IsExcluded(excludedPaths, request.RequestUri?.AbsolutePath));

                // Jaeger가 없는 환경에서 내보내기를 켜 두면 닿지 않는 곳으로 재시도만 쌓인다.
                // 수집기 주소가 있을 때만 보낸다. 없어도 TraceId는 그대로 만들어지므로 로그 상관은 살아 있다.
                if (!string.IsNullOrWhiteSpace(builder.Configuration[OtlpEndpointVariable]))
                {
                    tracing.AddOtlpExporter();
                }
            });
    }

    private static bool IsExcluded(string[] paths, string? path)
        => path is not null && paths.Any(excluded => path.StartsWith(excluded, StringComparison.OrdinalIgnoreCase));
}
