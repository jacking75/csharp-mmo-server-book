using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

using Serilog;

namespace SharedObservability;

/// <summary>
/// 웹 호스트가 아닌 서버(Gateway)에 운영용 HTTP 엔드포인트만 여는 최소 리스너.
/// 게임 트래픽은 SuperSocketLite TCP가 받고, 이 리스너는 /metrics(M02)·/health(M03)만 연다.
/// HTTP를 직접 파싱하는 대신 작은 WebApplication을 하나 더 세운다. 코드가 가장 적고
/// MapPrometheusScrapingEndpoint·MapHealthChecks 같은 기존 확장을 그대로 쓸 수 있기 때문이다.
/// </summary>
/// <param name="host">바깥 호스트의 DI. 헬스체크가 판정할 대상(Redis·Field 링크)이 여기 있다.</param>
/// <param name="port">리스너 포트. 서비스 포트와 겹치지 않아야 한다.</param>
/// <param name="configure">리스너 전용 DI에 서비스를 담는다(메트릭 수집기, 헬스체크 등).</param>
/// <param name="map">리스너에 엔드포인트를 연다.</param>
public sealed class AdminEndpointHost(IServiceProvider host, int port,
    Action<IServiceProvider, WebApplicationBuilder> configure, Action<WebApplication> map) : IHostedService
{
    private WebApplication? _app;

    public async Task StartAsync(CancellationToken token)
    {
        var builder = WebApplication.CreateSlimBuilder();
        // 운영 엔드포인트는 바깥에 노출할 이유가 없다. 루프백에만 연다.
        builder.WebHost.UseUrls($"http://127.0.0.1:{port}");
        // 로그는 바깥 호스트가 이미 구성한 Serilog 한 곳으로 모은다.
        builder.Logging.ClearProviders();
        builder.Services.AddSerilog();
        configure(host, builder);

        _app = builder.Build();
        map(_app);
        await _app.StartAsync(token);
    }

    public Task StopAsync(CancellationToken token) => _app?.StopAsync(token) ?? Task.CompletedTask;
}

public static class AdminEndpointHostExtensions
{
    public static void AddAdminEndpoints(this IHostApplicationBuilder builder, int port,
        Action<IServiceProvider, WebApplicationBuilder> configure, Action<WebApplication> map)
        => builder.Services.AddSingleton<IHostedService>(host => new AdminEndpointHost(host, port, configure, map));
}
