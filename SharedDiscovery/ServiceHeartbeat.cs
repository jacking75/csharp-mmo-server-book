using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using StackExchange.Redis;

namespace SharedDiscovery;

/// <summary>
/// "지금 몇 명을 들고 있는가"를 등록소에 실어 보내기 위한 창구. Field 가 구현한다.
/// 등록 내용을 만드는 쪽(기동 코드)은 이 값을 모르고, 아는 쪽(입장 등록소)은 등록을 모른다 —
/// 그 사이를 잇는 가장 얇은 연결이다.
/// </summary>
public interface IServiceLoadProbe
{
    int Characters { get; }
    int MaxCharacters { get; }
}

/// <summary>
/// 자기 등록을 주기적으로 밀어 넣고, 정상 종료 때 지운다.
///
/// 갱신 주기가 TTL 의 3분의 1인 것이 요점이다. Redis 가 잠깐 흔들려 한 번을 놓쳐도 등록이 사라지지 않고,
/// 프로세스가 정말 죽으면 TTL 안에 사라진다.
///
/// <b>등록은 live 가 아니라 ready 를 뜻한다.</b> 호스트가 시작됐다고 올리지 않고 readiness 검사가 통과한 뒤에 올린다.
/// 의존(DBWorker·표)이 아직 준비되지 않은 서버나, 종료를 시작해 readiness 가 내려간 서버가 등록소에 남아
/// Gateway·Login 이 그쪽으로 길을 내는 일을 막는다. 준비가 풀리면(종료 시작 포함) 등록을 곧바로 거둔다.
/// readiness 검사가 DI 에 없으면(<see cref="HealthCheckService"/> 미등록) 예전처럼 시작 즉시 올린다.
/// </summary>
public sealed class ServiceHeartbeat(ServiceRegistry registry, ServiceRegistration registration,
    ILogger<ServiceHeartbeat> logger, IServiceLoadProbe? load = null, HealthCheckService? health = null) : BackgroundService
{
    // SharedObservability 의 GameServerHealthChecks.ReadyTag 와 같은 값이다(이 라이브러리는 그쪽을 참조하지 않는다).
    private const string ReadyTag = "ready";

    // 준비 여부를 보는 간격. 갱신(TTL/3)보다 촘촘해야 기동 직후 등록이 늦지 않고, 종료 시작을 빨리 알아챈다.
    private static readonly TimeSpan ReadinessInterval = TimeSpan.FromSeconds(1);

    protected override async Task ExecuteAsync(CancellationToken token)
    {
        var announced = false;
        var lastAnnounceTick = 0L;
        using var timer = new PeriodicTimer(ReadinessInterval);

        try
        {
            do
            {
                var ready = await IsReadyAsync(token);
                if (ready && (!announced || Environment.TickCount64 - lastAnnounceTick >= Lifetime.TotalMilliseconds / 3))
                {
                    registry.Announce(Current());
                    lastAnnounceTick = Environment.TickCount64;

                    if (!announced)
                    {
                        logger.LogInformation("Service announced. Role={Role} Service={ServiceId} Channel={ChannelId}",
                            registration.Role, registration.ServiceId, registration.ChannelId);
                    }

                    announced = true;
                }
                else if (!ready && announced)
                {
                    registry.Withdraw(registration);
                    announced = false;
                    logger.LogWarning("Service withdrawn because it is not ready. Role={Role} Service={ServiceId}",
                        registration.Role, registration.ServiceId);
                }
            }
            while (await timer.WaitForNextTickAsync(token));
        }
        catch (OperationCanceledException)
        {
        }
    }

    private async Task<bool> IsReadyAsync(CancellationToken token)
    {
        if (health is null)
        {
            return true;
        }

        var report = await health.CheckHealthAsync(check => check.Tags.Contains(ReadyTag), token);
        return report.Status == HealthStatus.Healthy;
    }

    /// <summary>
    /// 지금 이 순간의 등록 내용. 주소는 기동할 때 정해지지만 점유율은 매번 다르다 —
    /// 박동마다 다시 읽지 않으면 등록소에 남는 숫자가 기동 직후의 0으로 굳는다.
    /// </summary>
    private ServiceRegistration Current()
        => load is null
            ? registration
            : registration with { Characters = load.Characters, MaxCharacters = load.MaxCharacters };

    public override async Task StopAsync(CancellationToken token)
    {
        // 가장 먼저 등록했으므로 호스트가 가장 나중에 멈춘다(AddServiceDiscovery 참고). 다른 서비스의 종료 절차가
        // 끝난 뒤에야 등록을 지우고, 박동을 멈추기 전에 지워서 마지막 박동이 다시 올리지 못하게 한다.
        registry.Withdraw(registration);
        await base.StopAsync(token);
    }

    private static TimeSpan Lifetime => ServiceRegistry.Lifetime;
}

public static class ServiceDiscoveryExtensions
{
    /// <summary>
    /// 이 프로세스를 등록소에 올린다. Redis 연결은 이미 DI 에 있는 것을 쓴다.
    ///
    /// 심장 박동을 <b>가장 먼저</b> 등록한다. 호스트가 등록 역순으로 멈추므로, 먼저 등록하면
    /// 가장 나중에 멈춘다 — 종료 절차가 끝날 때까지 자기 주소가 살아 있어야 남은 요청이 도착한다.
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
    /// 등록소가 쓸 Redis 연결을 만들어 DI 에 담는다.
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
    public static string ResolveAtStartup(
        ServiceRegistryConnections connections,
        ILoggerFactory loggers,
        int worldId,
        string role,
        string fallback)
        => new ServiceRegistry(connections, loggers.CreateLogger<ServiceRegistry>())
            .ResolveHttpBaseUrl(worldId, role, fallback);
}
