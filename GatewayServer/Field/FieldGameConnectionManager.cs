using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using GatewayServer.Handlers;
using GatewayServer.Networking;
using SharedProtocol;

namespace GatewayServer.Field;

public sealed partial class FieldGameConnectionManager(
    GatewayOptions options,
    FieldRouteTable routes,
    FieldAdmissionProcessor admissions,
    ClientConnectionRegistry connections,
    TimeProvider time,
    GatewayMetrics metrics,
    InternalTlsOptions tls,
    ILogger<FieldGameConnectionManager> logger) : BackgroundService
{
    private readonly GatewayOptions _options = options;
    private readonly InternalTlsOptions _tls = tls;
    private readonly GatewayMetrics _metrics = metrics;
    private readonly FieldRouteTable _routes = routes;
    private readonly FieldAdmissionProcessor _admissions = admissions;
    private readonly ClientConnectionRegistry _connections = connections;
    private readonly TimeProvider _time = time;
    private readonly ILogger<FieldGameConnectionManager> _logger = logger;
    // 열쇠가 (맵, 채널)이다. 같은 맵을 여러 Field 가 나눠 맡으므로 맵 번호만으로는 링크가 하나로 좁혀지지 않는다.
    private readonly ConcurrentDictionary<(int MapId, int ChannelId), Link> _links = new();

    /// <summary>
    /// 발견한 Field 에 전부 붙어 있는가. readiness가 읽는다.
    ///
    /// 아직 하나도 발견하지 못했으면 준비되지 않은 것으로 본다 — 그 상태의 Gateway 는
    /// 접속을 받아도 아무도 월드에 들여보낼 수 없기 때문이다.
    /// </summary>
    public bool AllLinksConnected
    {
        get
        {
            var routes = _routes.Routes;
            return routes.Count > 0 && routes.All(route => _links.ContainsKey((route.MapId, route.ChannelId)));
        }
    }

    public async Task<bool> ForwardMoveAsync(string sessionId, string admissionId, MoveInput input, CancellationToken token)
    {
        if (!TryGetLink(sessionId, admissionId, out var route, out var link))
        {
            return false;
        }

        return await link.SendAsync(new ForwardMoveInput
        {
            SessionId = sessionId,
            AdmissionId = admissionId,
            RouteEpoch = route.RouteEpoch,
            Input = input,
        }, InternalFieldPacketId.ForwardMoveInput, token);
    }

    public async Task<bool> ForwardPublicAsync(string sessionId, string admissionId, byte[] publicPacket, CancellationToken token)
    {
        if (!TryGetLink(sessionId, admissionId, out var route, out var link))
        {
            return false;
        }

        return await link.SendAsync(new ForwardClientPacket
        {
            SessionId = sessionId,
            AdmissionId = admissionId,
            RouteEpoch = route.RouteEpoch,
            PublicPacket = publicPacket,
        }, InternalFieldPacketId.ForwardClientPacket, token);
    }

    private bool TryGetLink(string sessionId, string admissionId, out FieldAdmissionCommand route, out Link link)
    {
        link = null;
        return _admissions.TryGetRoute(sessionId, admissionId, out route)
            && _links.TryGetValue((route.User.MapId, route.User.ChannelId), out link);
    }

    /// <summary>
    /// 발견된 Field 마다 링크 작업을 하나씩 돌린다.
    ///
    /// 예전에는 기동할 때 설정에 적힌 만큼 작업을 만들고 끝이었다. 지금은 등록소가 바뀌면 그에 맞춰
    /// 작업을 <b>새로 띄우고 거둔다</b> — Field 를 한 대 더 붙이거나 빼는 데 Gateway 재시작이 필요 없다.
    /// 주소가 바뀐 자리도 끊고 다시 맺는다. 같은 (맵, 채널)에 다른 프로세스가 올라온 것이기 때문이다.
    /// </summary>
    protected override async Task ExecuteAsync(CancellationToken token)
    {
        _metrics.ObserveFieldLinks(LinkStates);
        _metrics.ObserveFieldLinkSendWaiters(LinkSendWaiters);
        var running = new Dictionary<(int MapId, int ChannelId), LinkWorker>();
        try
        {
            while (!token.IsCancellationRequested)
            {
                var wanted = _routes.Routes.ToDictionary(route => (route.MapId, route.ChannelId));

                await RetireStaleLinksAsync(running, wanted);
                StartMissingLinks(running, wanted, token);

                await Task.Delay(TimeSpan.FromSeconds(1), token);
            }
        }
        catch (OperationCanceledException) { }
        finally
        {
            foreach (var worker in running.Values)
            {
                await worker.StopAsync();
            }
        }
    }

    /// <summary>등록소에서 사라졌거나 주소가 바뀐 자리의 링크 작업을 멈춘다.</summary>
    private async Task RetireStaleLinksAsync(Dictionary<(int MapId, int ChannelId), LinkWorker> running,
        Dictionary<(int MapId, int ChannelId), FieldRouteOptions> wanted)
    {
        foreach (var (key, worker) in running.ToArray())
        {
            if (wanted.TryGetValue(key, out var route) && route.SameEndpoint(worker.Route))
            {
                continue;
            }

            _logger.LogInformation("Field link retired. Map={MapId} Channel={ChannelId} Field={FieldInstanceName}",
                key.MapId, key.ChannelId, worker.Route.FieldInstanceName);
            await worker.StopAsync();
            running.Remove(key);
        }
    }

    /// <summary>아직 링크 작업이 없는 자리에 새로 띄운다.</summary>
    private void StartMissingLinks(Dictionary<(int MapId, int ChannelId), LinkWorker> running,
        Dictionary<(int MapId, int ChannelId), FieldRouteOptions> wanted, CancellationToken token)
    {
        foreach (var (key, route) in wanted.Where(entry => !running.ContainsKey(entry.Key)))
        {
            _logger.LogInformation("Field link starting. Map={MapId} Channel={ChannelId} Field={FieldInstanceName}",
                key.MapId, key.ChannelId, route.FieldInstanceName);
            var worker = new LinkWorker(route, token);
            worker.Start(RunLinkAsync);
            running[key] = worker;
        }
    }

    // 링크가 끊긴 채널은 그 채널의 모든 플레이어가 멈춘 것이므로 0이 그대로 장애 신호다.
    private IEnumerable<Measurement<int>> LinkStates()
        => _routes.Routes.Select(route => new Measurement<int>(_links.ContainsKey((route.MapId, route.ChannelId)) ? 1 : 0,
            new TagList { { "map", route.MapId }, { "channel", route.ChannelId } }));

    private IEnumerable<Measurement<int>> LinkSendWaiters()
        => _links.Select(link => new Measurement<int>(link.Value.SendWaiters,
            new TagList { { "map", link.Key.MapId }, { "channel", link.Key.ChannelId } }));
}
