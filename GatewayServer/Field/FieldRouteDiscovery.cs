using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using SharedDiscovery;

namespace GatewayServer.Field;

/// <summary>
/// 등록소를 주기적으로 읽어 <see cref="FieldRouteTable"/> 을 갈아 끼운다.
///
/// Field 한 대가 여러 맵을 맡을 수 있으므로(<c>ServedMapIds</c>) 등록 하나가 길 여러 개가 된다.
/// 채널은 프로세스마다 하나다 — 한 프로세스가 1채널과 2채널을 동시에 맡는 것은 "채널"이라는 말의 뜻에 어긋난다.
///
/// 조회가 실패하면(Redis 장애) 표를 <b>비우지 않는다</b>. 등록소가 안 보이는 것과 Field 가 죽은 것은
/// 다른 사건인데, 표를 비우면 그 순간 모든 접속자가 끊긴다. Field 가 정말 죽었다면 링크가 먼저 끊어져
/// 그쪽 경로로 정리된다.
/// </summary>
public sealed class FieldRouteDiscovery(
    GatewayOptions options,
    FieldRouteTable routes,
    ServiceRegistry registry,
    ILogger<FieldRouteDiscovery> logger) : BackgroundService
{
    public const string FieldRole = "field";

    protected override async Task ExecuteAsync(CancellationToken token)
    {
        var interval = TimeSpan.FromSeconds(Math.Clamp(options.FieldDiscoveryIntervalSeconds, 1, 60));
        TryRefresh();

        using var timer = new PeriodicTimer(interval);
        try
        {
            while (await timer.WaitForNextTickAsync(token))
            {
                TryRefresh();
            }
        }
        catch (OperationCanceledException) { }
    }

    private void TryRefresh()
    {
        try
        {
            Refresh();
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "Field route discovery refresh failed.");
        }
    }

    private void Refresh()
    {
        var registrations = registry.Lookup(options.WorldId, FieldRole);
        if (registrations.Count == 0)
        {
            return;
        }

        var discovered = registrations
            .SelectMany(registration => registration.MapIds.Select(mapId => new FieldRouteOptions
            {
                MapId = mapId,
                ChannelId = registration.ChannelId,
                FieldInstanceName = registration.ServiceId,
                HttpBaseUrl = registration.HttpBaseUrl,
                TcpHost = registration.TcpHost,
                TcpPort = registration.TcpPort,
            }))
            .ToArray();

        if (!routes.Update(discovered))
        {
            return;
        }

        logger.LogInformation("Field routes changed. Count={Count} Routes={Routes}",
            routes.Routes.Count,
            string.Join(", ", routes.Routes.Select(route => $"map{route.MapId}/ch{route.ChannelId}={route.FieldInstanceName}")));
    }
}
