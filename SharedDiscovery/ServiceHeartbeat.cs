using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using StackExchange.Redis;

namespace SharedDiscovery;

/// <summary>
/// 자기 등록을 주기적으로 밀어 넣고, 정상 종료 때 지운다(X02).
///
/// 주기가 TTL 의 3분의 1인 것이 요점이다. Redis 가 잠깐 흔들려 한 번을 놓쳐도 등록이 사라지지 않고,
/// 프로세스가 정말 죽으면 TTL 안에 사라진다.
/// </summary>
public sealed class ServiceHeartbeat(ServiceRegistry registry, ServiceRegistration registration, ILogger<ServiceHeartbeat> logger)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken token)
    {
        registry.Announce(registration);
        logger.LogInformation("Service announced. Role={Role} Service={ServiceId} Channel={ChannelId}",
            registration.Role, registration.ServiceId, registration.ChannelId);
        using var timer = new PeriodicTimer(Lifetime / 3);
        try
        {
            while (await timer.WaitForNextTickAsync(token)) registry.Announce(registration);
        }
        catch (OperationCanceledException) { }
    }

    public override async Task StopAsync(CancellationToken token)
    {
        // 등록을 먼저 지운다. 그래야 종료를 시작한 프로세스로 새 요청이 흘러들지 않는다(O01).
        registry.Withdraw(registration);
        await base.StopAsync(token);
    }

    private static TimeSpan Lifetime => ServiceRegistry.Lifetime;
}

public static class ServiceDiscoveryExtensions
{
    /// <summary>
    /// 이 프로세스를 등록소에 올린다(X02). Redis 연결은 이미 DI 에 있는 것을 쓴다.
    ///
    /// 심장 박동을 <b>가장 먼저</b> 등록한다. 호스트가 등록 역순으로 멈추므로, 먼저 등록하면
    /// 가장 나중에 멈춘다 — 종료 절차(O01)가 끝날 때까지 자기 주소가 살아 있어야 남은 요청이 도착한다.
    /// 실제로 "새 손님을 받지 않는다"는 readiness 가 알린다.
    /// </summary>
    public static IServiceCollection AddServiceDiscovery(this IServiceCollection services, ServiceRegistration registration)
    {
        services.AddSingleton<ServiceRegistry>();
        services.AddSingleton(registration);
        services.AddHostedService<ServiceHeartbeat>();
        return services;
    }

    /// <summary>
    /// 등록소에 기대지 않고 한 번만 읽는다. 기동 시점에 의존 서비스 주소를 찾을 때 쓴다.
    /// Redis 가 아직 아무것도 모르면 설정에 적힌 값을 그대로 쓴다 — 첫 기동의 씨앗이다.
    /// </summary>
    public static string ResolveAtStartup(IConnectionMultiplexer redis, ILoggerFactory loggers, int worldId, string role, string fallback)
        => new ServiceRegistry(redis, loggers.CreateLogger<ServiceRegistry>()).ResolveHttpBaseUrl(worldId, role, fallback);
}
