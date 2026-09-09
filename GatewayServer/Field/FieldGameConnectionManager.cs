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
    private readonly ConcurrentDictionary<int, Link> _links = new();

    /// <summary>모든 맵 링크가 붙어 있는가. 하나라도 끊겼으면 그 맵의 플레이어를 받을 수 없다. readiness(M03)가 읽는다.</summary>
    public bool AllLinksConnected => _routes.Routes.All(route => _links.ContainsKey(route.MapId));

    public async Task<bool> ForwardMoveAsync(string sessionId, string admissionId, MoveInput input, CancellationToken token)
    {
        if (!_admissions.TryGetRoute(sessionId, admissionId, out var route) || !_links.TryGetValue(route.User.MapId, out var link)) return false;
        return await link.SendAsync(new ForwardMoveInput { SessionId = sessionId, AdmissionId = admissionId, RouteEpoch = route.RouteEpoch, Input = input }, InternalFieldPacketId.ForwardMoveInput, token);
    }

    public async Task<bool> ForwardPublicAsync(string sessionId, string admissionId, byte[] publicPacket, CancellationToken token)
    {
        if (!_admissions.TryGetRoute(sessionId, admissionId, out var route) || !_links.TryGetValue(route.User.MapId, out var link)) return false;
        return await link.SendAsync(new ForwardClientPacket
        {
            SessionId = sessionId,
            AdmissionId = admissionId,
            RouteEpoch = route.RouteEpoch,
            PublicPacket = publicPacket,
        }, InternalFieldPacketId.ForwardClientPacket, token);
    }

    protected override Task ExecuteAsync(CancellationToken token)
    {
        _metrics.ObserveFieldLinks(LinkStates);
        return Task.WhenAll(_routes.Routes.Select(route => RunLinkAsync(route, token)));
    }

    // 링크가 끊긴 맵은 그 맵의 모든 플레이어가 멈춘 것이므로 0이 그대로 장애 신호다.
    private IEnumerable<Measurement<int>> LinkStates()
        => _routes.Routes.Select(route => new Measurement<int>(_links.ContainsKey(route.MapId) ? 1 : 0,
            new TagList { { "map", route.MapId } }));

    private async Task RunLinkAsync(FieldRouteOptions route, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try
            {
                using var client = new TcpClient();
                await client.ConnectAsync(route.TcpHost, route.TcpPort, token);
                // TLS를 켰으면 지문이 맞는 Field 하나만 통과한다. 내부망이라도 평문으로 두면
                // 그 안에 들어온 누구든 이동·전투 패킷을 읽고 끼워 넣을 수 있다(S02).
                var stream = _tls.Enabled
                    ? await InternalTls.AuthenticateClientAsync(client.GetStream(), route.TcpHost, _tls.Thumbprint, token)
                    : client.GetStream();
                var link = new Link(stream, _time);
                var hello = new GatewayHello { ProtocolVersion = 1, MapDataVersion = MapCatalog.MapDataVersion, GatewayInstanceId = _admissions.GatewayInstanceId, WorldId = _options.WorldId, InternalKey = _options.FieldInternalKey };
                if (!await link.SendAsync(hello, InternalFieldPacketId.GatewayHello, token) || !await ReceiveHelloAsync(link, route.MapId, token)) throw new IOException("Field hello was rejected.");
                _links[route.MapId] = link;
                using var linkCancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
                var receive = ReceiveLoopAsync(link, linkCancellation.Token);
                var ping = PingLoopAsync(link, linkCancellation.Token);
                var completed = await Task.WhenAny(receive, ping);
                linkCancellation.Cancel();
                await completed;
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { break; }
            catch (Exception exception) { _logger.LogWarning(exception, "Field game link disconnected. Map={MapId}", route.MapId); }
            finally { _links.TryRemove(route.MapId, out _); _admissions.CloseMap(route.MapId); }
            try { await Task.Delay(TimeSpan.FromSeconds(1), token); } catch (OperationCanceledException) { break; }
        }
    }

    private async Task<bool> ReceiveHelloAsync(Link link, int mapId, CancellationToken token)
    {
        var packet = await ReadPacketAsync(link.Stream, token);
        var hello = packet is null || PacketHeader.ReadId(packet) != (ushort)InternalFieldPacketId.FieldHello ? null : MemoryPackSerializer.Deserialize<FieldHello>(packet);
        return hello is { Result: 0 } && hello.WorldId == _options.WorldId && hello.ServedMapIds.Contains(mapId);
    }

    /// <summary>
    /// Field 가 클라이언트로 보낼 수 있는 패킷 번호. 목록에 없는 것은 내보내지 않는다.
    ///
    /// 허용 목록인 이유는 Field 가 만든 바이트가 그대로 클라이언트에게 나가기 때문이다.
    /// 새 기능을 넣고 여기에 더하는 것을 잊으면 그 응답은 조용히 사라진다 — 실제로 C04·C05 에서 한 번 그랬다.
    /// </summary>
    private static readonly HashSet<ushort> ForwardableToClient =
    [
        (ushort)PacketId.EntityEnter, (ushort)PacketId.EntityDelta, (ushort)PacketId.EntityLeave,
        (ushort)PacketId.MapChanged, (ushort)PacketId.EquipmentInventoryResponse, (ushort)PacketId.ChangeEquipmentResponse,
        (ushort)PacketId.AppearanceChanged, (ushort)PacketId.SkillListResponse, (ushort)PacketId.SkillUsed,
        (ushort)PacketId.PlayerDied, (ushort)PacketId.PlayerRevived, (ushort)PacketId.CharacterProgress,
        (ushort)PacketId.NpcKilled, (ushort)PacketId.DiscardItemResponse,
        // 6단계 콘텐츠(C04·C05).
        (ushort)PacketId.ShopCommandResponse, (ushort)PacketId.MailListResponse, (ushort)PacketId.MailClaimResponse,
        (ushort)PacketId.QuestListResponse, (ushort)PacketId.QuestCommandResponse, (ushort)PacketId.TradeStateNotice,
    ];

    private async Task ReceiveLoopAsync(Link link, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            var packet = await ReadPacketAsync(link.Stream, token);
            if (packet is null) return;
            var packetId = PacketHeader.ReadId(packet);
            if (packetId == (ushort)InternalFieldPacketId.LinkPong)
            {
                var pong = MemoryPackSerializer.Deserialize<LinkPong>(packet);
                if (pong is not null) link.ConfirmPong(pong.Sequence);
                continue;
            }
            if (packetId == (ushort)InternalFieldPacketId.FieldTransferRequest)
            {
                var transfer = MemoryPackSerializer.Deserialize<FieldTransferRequest>(packet);
                if (transfer is not null) _ = _admissions.TransferAsync(transfer, CancellationToken.None);
                continue;
            }
            if (packetId != (ushort)InternalFieldPacketId.ForwardPublicPacket) continue;
            var forwarded = MemoryPackSerializer.Deserialize<ForwardPublicPacket>(packet);
            if (forwarded is null || forwarded.PublicPacket.Length < PacketHeader.Size || forwarded.PublicPacket.Length > PacketHeader.MaxFrameSize) continue;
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
            _connections.Send(forwarded.SessionId, forwarded.PublicPacket);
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

    private static async Task<byte[]> ReadPacketAsync(Stream stream, CancellationToken token)
    {
        var header = new byte[PacketHeader.Size]; await ReadExactAsync(stream, header, token);
        var size = BitConverter.ToUInt16(header, PacketHeader.MemoryPackStartPos);
        if (size < PacketHeader.Size || size > PacketHeader.MaxFrameSize) throw new InvalidDataException("Field frame size is invalid.");
        var packet = new byte[size]; Buffer.BlockCopy(header, 0, packet, 0, header.Length); await ReadExactAsync(stream, packet.AsMemory(PacketHeader.Size), token); return packet;
    }
    private static async Task ReadExactAsync(Stream stream, Memory<byte> buffer, CancellationToken token) { var offset = 0; while (offset < buffer.Length) { var read = await stream.ReadAsync(buffer[offset..], token); if (read == 0) throw new IOException("Field link closed."); offset += read; } }

    // pong이 얼마나 오래 안 왔는지를 재므로 단조 증가 눈금을 쓴다.
    private sealed class Link(Stream stream, TimeProvider time)
    {
        private readonly SemaphoreSlim _sendLock = new(1, 1);
        private readonly TimeProvider _time = time;
        private long _pingSequence;
        private long _lastPongTimestamp = time.GetTimestamp();
        public Stream Stream { get; } = stream;
        public TimeSpan PongAge => _time.GetElapsedTime(Interlocked.Read(ref _lastPongTimestamp));
        public long NextPing() => Interlocked.Increment(ref _pingSequence);
        public void ConfirmPong(long sequence)
        {
            if (sequence <= Volatile.Read(ref _pingSequence)) Interlocked.Exchange(ref _lastPongTimestamp, _time.GetTimestamp());
        }
        public async Task<bool> SendAsync<T>(T message, InternalFieldPacketId id, CancellationToken token) where T : PacketBase
        {
            var bytes = MemoryPackSerializer.Serialize(message); PacketHeader.Write(bytes, PacketId.MoveInput); PacketHeader.WriteId(bytes, (ushort)id);
            await _sendLock.WaitAsync(token);
            try { await Stream.WriteAsync(bytes, token); return true; }
            catch (IOException) { return false; }
            finally { _sendLock.Release(); }
        }
    }
}
