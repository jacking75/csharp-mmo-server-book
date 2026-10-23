using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;

namespace SharedObservability;

// 6개 서버가 같은 방식으로 메트릭을 붙인다.
// 게임 지표는 각 서버의 Meter가 만들고, 여기서는 그 Meter를 수집기에 등록해 /metrics로 내보내기만 한다.
public static class GameServerMetrics
{
    // Prometheus가 긁어 갈 경로. 6개 서버가 같은 경로를 쓴다.
    public const string ScrapePath = "/metrics";

    public static void AddGameServerMetrics(this IHostApplicationBuilder builder, string serviceName, params string[] meterNames)
    {
        builder.Services.AddOpenTelemetry()
            // 서비스 이름은 Prometheus의 target_info로 나간다. 어느 프로세스의 수치인지 구분하는 근거다.
            .ConfigureResource(resource => resource.AddService(serviceName))
            .WithMetrics(metrics => metrics
                .AddMeter(meterNames)
                // 게임 로그를 보내는 서버(Gateway·Field)의 버린 수와 큐 깊이. 쓰지 않는 서버에서는 시계열이 생기지 않는다.
                .AddMeter(GameLogClient.MeterName)
                // 로그 싱크가 버린 수. 모든 서버가 같은 싱크를 쓴다.
                .AddMeter(GameServerLogging.LogSinkMonitor.MeterName)
                // GC 컬렉션·일시정지, 할당률, ThreadPool 큐 길이는 런타임 계측이 전부 준다. 직접 만들지 않는다.
                .AddRuntimeInstrumentation()
                // 엔드포인트별 요청율·지연(http.server.request.duration)과 서버 간 호출 지연도 기본 계측이 준다.
                .AddAspNetCoreInstrumentation()
                .AddHttpClientInstrumentation()
                .AddPrometheusExporter());
    }

    public static void MapGameServerMetrics(this IEndpointRouteBuilder endpoints)
        => endpoints.MapPrometheusScrapingEndpoint(ScrapePath);
}
