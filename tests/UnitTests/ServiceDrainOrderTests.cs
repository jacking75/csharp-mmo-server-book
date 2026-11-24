using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using SharedObservability;
using Xunit;

namespace UnitTests;

/// <summary>
/// drain 은 다른 서비스가 멈추기 전에 돌아야 한다. 웹 서버(Kestrel)도 호스트 서비스라서, drain 이 StopAsync 에서 돌면
/// 웹 서버가 먼저 닫혀 drain 도중 liveness·readiness 가 응답하지 않았다(오케스트레이터가 마무리 중인 프로세스를 죽일 수 있다).
/// </summary>
public sealed class ServiceDrainOrderTests
{
    [Fact]
    public async Task 마무리는_다른_호스트_서비스의_StopAsync가_시작되기_전에_돈다()
    {
        var events = new List<string>();
        var builder = Host.CreateApplicationBuilder();
        builder.Services.AddSingleton<IHostedService>(new RecordingService(events));
        builder.Services.AddServiceDrain();
        builder.Services.AddServiceDrainHandler(_ => async _ =>
        {
            events.Add("drain-start");
            await Task.Delay(50);
            events.Add("drain-end");
        });

        using var host = builder.Build();
        await host.StartAsync();
        await host.StopAsync();

        Assert.Equal(["drain-start", "drain-end", "other-stop"], events);
        Assert.True(host.Services.GetRequiredService<ServiceDrainState>().IsDraining);
    }

    private sealed class RecordingService(List<string> events) : IHostedService
    {
        public Task StartAsync(CancellationToken token) => Task.CompletedTask;

        public Task StopAsync(CancellationToken token)
        {
            events.Add("other-stop");
            return Task.CompletedTask;
        }
    }
}
