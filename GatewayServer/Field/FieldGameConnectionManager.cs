using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using MemoryPack;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using GatewayServer.Handlers;
using GatewayServer.Networking;
using SharedObservability;
using SharedProtocol;
using SharedWorld;

namespace GatewayServer.Field;

public sealed class FieldGameConnectionManager(GatewayOptions options, FieldRouteTable routes, FieldAdmissionProcessor admissions, ClientConnectionRegistry connections, TimeProvider time, GatewayMetrics metrics, InternalTlsOptions tls, ILogger<FieldGameConnectionManager> logger) : BackgroundService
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
        if (!_admissions.TryGetRoute(sessionId, admissionId, out var route) || !_links.TryGetValue((route.User.MapId, route.User.ChannelId), out var link)) return false;
        return await link.SendAsync(new ForwardMoveInput { SessionId = sessionId, AdmissionId = admissionId, RouteEpoch = route.RouteEpoch, Input = input }, InternalFieldPacketId.ForwardMoveInput, token);
    }

    public async Task<bool> ForwardPublicAsync(string sessionId, string admissionId, byte[] publicPacket, CancellationToken token)
    {
        if (!_admissions.TryGetRoute(sessionId, admissionId, out var route) || !_links.TryGetValue((route.User.MapId, route.User.ChannelId), out var link)) return false;
        return await link.SendAsync(new ForwardClientPacket
        {
            SessionId = sessionId,
            AdmissionId = admissionId,
            RouteEpoch = route.RouteEpoch,
            PublicPacket = publicPacket,
        }, InternalFieldPacketId.ForwardClientPacket, token);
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

                foreach (var (key, worker) in running.ToArray())
                {
                    if (wanted.TryGetValue(key, out var route) && route.SameEndpoint(worker.Route)) continue;
                    _logger.LogInformation("Field link retired. Map={MapId} Channel={ChannelId} Field={FieldInstanceName}",
                        key.MapId, key.ChannelId, worker.Route.FieldInstanceName);
                    await worker.StopAsync();
                    running.Remove(key);
                }

                foreach (var (key, route) in wanted.Where(entry => !running.ContainsKey(entry.Key)))
                {
                    _logger.LogInformation("Field link starting. Map={MapId} Channel={ChannelId} Field={FieldInstanceName}",
                        key.MapId, key.ChannelId, route.FieldInstanceName);
                    var worker = new LinkWorker(route, token);
                    worker.Start(RunLinkAsync);
                    running[key] = worker;
                }

                await Task.Delay(TimeSpan.FromSeconds(1), token);
            }
        }
        catch (OperationCanceledException) { }
        finally
        {
            foreach (var worker in running.Values) await worker.StopAsync();
        }
    }

    /// <summary>링크 작업 하나와 그것을 멈추는 손잡이.</summary>
    private sealed class LinkWorker(FieldRouteOptions route, CancellationToken hostToken)
    {
        private readonly CancellationTokenSource _cancellation = CancellationTokenSource.CreateLinkedTokenSource(hostToken);
        private Task _task = Task.CompletedTask;
        public FieldRouteOptions Route { get; } = route;

        public void Start(Func<FieldRouteOptions, CancellationToken, Task> run) => _task = run(Route, _cancellation.Token);

        public async Task StopAsync()
        {
            await _cancellation.CancelAsync();
            try { await _task; } catch (OperationCanceledException) { }
            _cancellation.Dispose();
        }
    }

    // 링크가 끊긴 채널은 그 채널의 모든 플레이어가 멈춘 것이므로 0이 그대로 장애 신호다.
    private IEnumerable<Measurement<int>> LinkStates()
        => _routes.Routes.Select(route => new Measurement<int>(_links.ContainsKey((route.MapId, route.ChannelId)) ? 1 : 0,
            new TagList { { "map", route.MapId }, { "channel", route.ChannelId } }));

    private IEnumerable<Measurement<int>> LinkSendWaiters()
        => _links.Select(link => new Measurement<int>(link.Value.SendWaiters,
            new TagList { { "map", link.Key.MapId }, { "channel", link.Key.ChannelId } }));

    private async Task RunLinkAsync(FieldRouteOptions route, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try
            {
                using var client = new TcpClient();
                await client.ConnectAsync(route.TcpHost, route.TcpPort, token);
                // TLS를 켰으면 지문이 맞는 Field 하나만 통과한다. 내부망이라도 평문으로 두면
                // 그 안에 들어온 누구든 이동·전투 패킷을 읽고 끼워 넣을 수 있다.
                var stream = _tls.Enabled
                    ? await InternalTls.AuthenticateClientAsync(client.GetStream(), route.TcpHost, _tls.Thumbprint, token)
                    : client.GetStream();
                var link = new Link(stream, _time);
                var hello = new GatewayHello { ProtocolVersion = 1, MapDataVersion = MapCatalog.MapDataVersion, GatewayInstanceId = _admissions.GatewayInstanceId, WorldId = _options.WorldId, InternalKey = _options.FieldInternalKey };
                if (!await link.SendAsync(hello, InternalFieldPacketId.GatewayHello, token) || !await ReceiveHelloAsync(link, route, token)) throw new IOException("Field hello was rejected.");
                _links[(route.MapId, route.ChannelId)] = link;
                using var linkCancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
                var receive = ReceiveLoopAsync(link, linkCancellation.Token);
                var ping = PingLoopAsync(link, linkCancellation.Token);
                var completed = await Task.WhenAny(receive, ping);
                linkCancellation.Cancel();
                await completed;
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { break; }
            catch (Exception exception) { _logger.LogWarning(exception, "Field game link disconnected. Map={MapId} Channel={ChannelId}", route.MapId, route.ChannelId); }
            finally { _links.TryRemove((route.MapId, route.ChannelId), out _); _admissions.CloseChannel(route.MapId, route.ChannelId); }
            try { await Task.Delay(TimeSpan.FromSeconds(1), token); } catch (OperationCanceledException) { break; }
        }
    }

    private async Task<bool> ReceiveHelloAsync(Link link, FieldRouteOptions route, CancellationToken token)
    {
        if (!await link.Receive.ReadFrameAsync(link.Stream, token)) return false;
        var hello = PacketHeader.ReadId(link.Receive.Frame.Span) != (ushort)InternalFieldPacketId.FieldHello
            ? null : MemoryPackSerializer.Deserialize<FieldHello>(link.Receive.Frame.Span);
        // 채널까지 확인한다. 설정이 어긋나 다른 채널의 Field 에 붙으면 그 사실이 드러나지 않은 채
        // 입장만 계속 거절되므로, 붙는 순간에 막는다.
        return hello is { Result: 0 } && hello.WorldId == _options.WorldId && hello.ChannelId == route.ChannelId
            && hello.ServedMapIds.Contains(route.MapId);
    }

    /// <summary>
    /// Field 가 클라이언트로 보낼 수 있는 패킷 번호. 목록에 없는 것은 내보내지 않는다.
    ///
    /// 허용 목록인 이유는 Field 가 만든 바이트가 그대로 클라이언트에게 나가기 때문이다.
    /// 새 기능을 넣고 여기에 더하는 것을 잊으면 그 응답은 조용히 사라진다 — 실제로 콘텐츠 명령을 추가할 때 한 번 그랬다.
    /// </summary>
    private static readonly HashSet<ushort> ForwardableToClient =
    [
        (ushort)PacketId.EntityEnter, (ushort)PacketId.EntityDelta, (ushort)PacketId.EntityLeave,
        (ushort)PacketId.MapChanged, (ushort)PacketId.EquipmentInventoryResponse, (ushort)PacketId.ChangeEquipmentResponse,
        (ushort)PacketId.AppearanceChanged, (ushort)PacketId.SkillListResponse, (ushort)PacketId.SkillUsed,
        (ushort)PacketId.PlayerDied, (ushort)PacketId.PlayerRevived, (ushort)PacketId.CharacterProgress,
        (ushort)PacketId.NpcKilled, (ushort)PacketId.DiscardItemResponse,
        // Field 가 채널 변경을 거절할 때(전이 중이면 Busy 등)의 응답. 성공·채널 없음은 Gateway 가 직접 보낸다.
        (ushort)PacketId.ChannelChangeResponse,
        // 6단계 콘텐츠.
        (ushort)PacketId.ShopCommandResponse, (ushort)PacketId.MailListResponse, (ushort)PacketId.MailClaimResponse,
        (ushort)PacketId.QuestListResponse, (ushort)PacketId.QuestCommandResponse, (ushort)PacketId.TradeStateNotice,
    ];

    internal static IReadOnlySet<ushort> ForwardablePacketIds => ForwardableToClient;

    private async Task ReceiveLoopAsync(Link link, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            if (!await link.Receive.ReadFrameAsync(link.Stream, token)) return;
            var packetId = PacketHeader.ReadId(link.Receive.Frame.Span);
            if (packetId == (ushort)InternalFieldPacketId.LinkPong)
            {
                var pong = MemoryPackSerializer.Deserialize<LinkPong>(link.Receive.Frame.Span);
                if (pong is not null) link.ConfirmPong(pong.Sequence);
                continue;
            }
            if (packetId == (ushort)InternalFieldPacketId.FieldTransferRequest)
            {
                var transfer = MemoryPackSerializer.Deserialize<FieldTransferRequest>(link.Receive.Frame.Span);
                if (transfer is not null)
                    _admissions.TransferAsync(transfer, CancellationToken.None).Observe(_logger, "field transfer request handling");
                continue;
            }
            if (packetId != (ushort)InternalFieldPacketId.ForwardPublicPacket) continue;
            // 전달 프레임은 MemoryPack 이 아니라 손으로 짠 배치다. 그래야 Field 가 빌린 버퍼의
            // 남는 부분을 링크로 내보내지 않는다 — 배치는 ForwardPublicFrame 한 곳에만 있다.
            if (!ForwardPublicFrame.TryRead(link.Receive.Frame.Span, out var forwarded)) continue;
            // 입장 절차가 아직 끝나지 않은(pending) 세션의 패킷도 내보낸다.
            //
            // Field는 입장을 받아들인 순간부터 그 세션의 시야를 만들기 시작하는데, Gateway가 자기 쪽
            // 등록을 마치는 것은 그보다 조금 뒤다. 그 짧은 사이의 패킷을 버리면 첫 EntityEnter가 사라지고,
            // Field는 "이미 보냈다"고 기억하므로 그 엔티티는 두 번 다시 오지 않는다 — 화면에 영영 안 보인다.
            // 오류도 로그도 남지 않는 종류의 결함이라 여기서 막는다.
            if (!_admissions.TryGetDeliveryRoute(forwarded.SessionId, forwarded.AdmissionId, out var route)
                || route.RouteEpoch != forwarded.RouteEpoch || !_connections.IsConnected(forwarded.SessionId))
            {
                _metrics.ForwardDropped();
                continue;
            }
            if (!ForwardableToClient.Contains(PacketHeader.ReadId(forwarded.PublicPacket))) continue;
            // 링크 수신 버퍼는 다음 프레임에서 되쓰이고 SuperSocketLite 의 송신은 비동기다.
            // 그래서 내보낼 바이트는 여기서 반드시 복사한다.
            _connections.Send(forwarded.SessionId, forwarded.PublicPacket.ToArray());
        }
    }

    private async Task PingLoopAsync(Link link, CancellationToken token)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(5));
        while (await timer.WaitForNextTickAsync(token))
        {
            var sequence = link.NextPing();
            if (!await link.SendAsync(new LinkPing { Sequence = sequence }, InternalFieldPacketId.LinkPing, token)
                || link.PongAge > TimeSpan.FromSeconds(10))
                throw new IOException("Field link ping timed out.");
        }
    }

    // pong이 얼마나 오래 안 왔는지를 재므로 단조 증가 눈금을 쓴다.
    private sealed class Link(Stream stream, TimeProvider time)
    {
        private readonly SemaphoreSlim _sendLock = new(1, 1);
        private readonly TimeProvider _time = time;
        // 링크마다 하나씩 두고 계속 되쓴다. 송신은 자물쇠가, 수신은 루프 하나가 순서를 보장한다.
        private readonly PacketFrameBuffer _send = new();
        private long _pingSequence;
        private int _sendWaiters;
        private long _lastPongTimestamp = time.GetTimestamp();
        public PacketFrameBuffer Receive { get; } = new();
        public Stream Stream { get; } = stream;
        public TimeSpan PongAge => _time.GetElapsedTime(Interlocked.Read(ref _lastPongTimestamp));
        /// <summary>송신 잠금을 기다리는 호출 수. 잠금은 상한 없는 대기열이라 이 값이 유일한 깊이 계기다.</summary>
        public int SendWaiters => Volatile.Read(ref _sendWaiters);
        public long NextPing() => Interlocked.Increment(ref _pingSequence);
        public void ConfirmPong(long sequence)
        {
            if (sequence <= Volatile.Read(ref _pingSequence)) Interlocked.Exchange(ref _lastPongTimestamp, _time.GetTimestamp());
        }
        public async Task<bool> SendAsync<T>(T message, InternalFieldPacketId id, CancellationToken token) where T : PacketBase
        {
            // 직렬화를 자물쇠 안에서 한다. 버퍼가 하나뿐이라 만드는 동안 남이 끼어들면 안 된다.
            Interlocked.Increment(ref _sendWaiters);
            try { await _sendLock.WaitAsync(token); }
            finally { Interlocked.Decrement(ref _sendWaiters); }
            try { await Stream.WriteAsync(_send.Write(message, (ushort)id), token); return true; }
            catch (IOException) { return false; }
            finally { _sendLock.Release(); }
        }
    }
}
