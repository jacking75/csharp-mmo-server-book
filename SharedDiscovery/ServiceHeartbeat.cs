using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using StackExchange.Redis;

namespace SharedDiscovery;

/// <summary>
/// "지금 몇 명을 들고 있는가"를 등록소에 실어 보내기 위한 창구(P10). Field 가 구현한다.
/// 등록 내용을 만드는 쪽(기동 코드)은 이 값을 모르고, 아는 쪽(입장 등록소)은 등록을 모른다 —
/// 그 사이를 잇는 가장 얇은 연결이다.
/// </summary>
public interface IServiceLoadProbe
{
    int Characters { get; }
    int MaxCharacters { get; }
}

/// <summary>
/// 자기 등록을 주기적으로 밀어 넣고, 정상 종료 때 지운다(X02).
///
/// 주기가 TTL 의 3분의 1인 것이 요점이다. Redis 가 잠깐 흔들려 한 번을 놓쳐도 등록이 사라지지 않고,
/// 프로세스가 정말 죽으면 TTL 안에 사라진다.
/// </summary>
public sealed class ServiceHeartbeat(ServiceRegistry registry, ServiceRegistration registration,
    ILogger<ServiceHeartbeat> logger, IServiceLoadProbe? load = null) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken token)
    {
        registry.Announce(Current());
        logger.LogInformation("Service announced. Role={Role} Service={ServiceId} Channel={ChannelId}",
            registration.Role, registration.ServiceId, registration.ChannelId);
        using var timer = new PeriodicTimer(Lifetime / 3);
        try
        {
            while (await timer.WaitForNextTickAsync(token)) registry.Announce(Current());
        }
        catch (OperationCanceledException) { }
    }

    /// <summary>
    /// 지금 이 순간의 등록 내용(P10). 주소는 기동할 때 정해지지만 점유율은 매번 다르다 —
    /// 박동마다 다시 읽지 않으면 등록소에 남는 숫자가 기동 직후의 0으로 굳는다.
    /// </summary>
    private ServiceRegistration Current()
        => load is null ? registration : registration with { Characters = load.Characters, MaxCharacters = load.MaxCharacters };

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
    /// 등록소가 쓸 Redis 연결을 만들어 DI 에 담는다(P04).
    /// <c>Discovery:Redis</c> 를 비우면 게임 Redis 하나를 그대로 쓴다 — 예전 동작 그대로다.
    /// </summary>
    public static IServiceCollection AddServiceRegistryConnections(this IServiceCollection services,
        IConfiguration configuration, IConnectionMultiplexer gameRedis, ILogger logger)
        => services.AddSingleton(ServiceRegistryConnections.Create(
            configuration[ServiceRegistryConnections.ConfigurationKey], gameRedis, logger));

    /// <summary>
    /// 등록소에 기대지 않고 한 번만 읽는다. 기동 시점에 의존 서비스 주소를 찾을 때 쓴다.
    /// Redis 가 아직 아무것도 모르면 설정에 적힌 값을 그대로 쓴다 — 첫 기동의 씨앗이다.
    /// </summary>
    public static string ResolveAtStartup(ServiceRegistryConnections connections, ILoggerFactory loggers, int worldId, string role, string fallback)
        => new ServiceRegistry(connections, loggers.CreateLogger<ServiceRegistry>()).ResolveHttpBaseUrl(worldId, role, fallback);
}
