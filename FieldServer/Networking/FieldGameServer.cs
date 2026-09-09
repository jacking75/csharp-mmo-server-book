using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using MemoryPack;
using SharedProtocol;
using SharedWorld;
using FieldServer.Infrastructure;
using FieldServer.World;

namespace FieldServer.Networking;

public sealed class FieldGameServer(FieldOptions options, FieldRuntime runtime, InternalTlsOptions tls, IConfiguration configuration, ILogger<FieldGameServer> logger) : BackgroundService
{
    private readonly FieldOptions _options = options;
    private readonly FieldRuntime _runtime = runtime;
    private readonly InternalTlsOptions _tls = tls;
    private readonly string _internalKey = configuration["Field:InternalKey"] ?? string.Empty;
    private readonly ILogger<FieldGameServer> _logger = logger;
    private readonly string _instanceId = Guid.NewGuid().ToString("N");
    private X509Certificate2? _certificate;

    protected override async Task ExecuteAsync(CancellationToken token)
    {
        // 인증서는 한 번만 읽는다. 링크마다 다시 읽으면 파일 IO가 접속 경로에 들어간다.
        _certificate = _tls.Enabled ? InternalTls.LoadCertificate(_tls) : null;
        _logger.LogInformation("Field game link listening. Port={Port} Tls={Tls}", _options.GameTcpPort, _certificate is not null);
        var listener = new TcpListener(IPAddress.Any, _options.GameTcpPort);
        listener.Start();
        try
        {
            while (!token.IsCancellationRequested)
            {
                var client = await listener.AcceptTcpClientAsync(token);
                _ = ServeAsync(client, token);
            }
        }
        finally { listener.Stop(); }
    }

    private async Task ServeAsync(TcpClient client, CancellationToken token)
    {
        using (client)
        using (var raw = client.GetStream())
        {
            Stream stream = raw;
            try
            {
                if (_certificate is not null) stream = await InternalTls.AuthenticateServerAsync(raw, _certificate, token);
                var helloPacket = await ReadPacketAsync(stream, token);
                var hello = helloPacket is null || PacketHeader.ReadId(helloPacket) != (ushort)InternalFieldPacketId.GatewayHello ? null : MemoryPackSerializer.Deserialize<GatewayHello>(helloPacket);
                if (hello is null || hello.ProtocolVersion != 1 || hello.WorldId != _options.WorldId || hello.MapDataVersion != MapCatalog.MapDataVersion
                    || !InternalSecurity.KeyMatches(hello.InternalKey, _internalKey) || !Guid.TryParseExact(hello.GatewayInstanceId, "N", out _)) return;
                var session = new LinkSession(stream, hello.GatewayInstanceId);
                await session.SendAsync(new FieldHello { Result = 0, FieldInstanceId = _instanceId, WorldId = _options.WorldId, ServedMapIds = ServedMaps() }, InternalFieldPacketId.FieldHello, token);
                using var snapshotCancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
                var snapshotTask = SendOutboundAsync(session, snapshotCancellation.Token);
                await ReceiveInputsAsync(session, token);
                snapshotCancellation.Cancel();
                await IgnoreCancellationAsync(snapshotTask);
            }
            catch (Exception exception) when (exception is IOException or SocketException or InvalidDataException
                or OperationCanceledException or System.Security.Authentication.AuthenticationException)
            {
                _logger.LogDebug(exception, "Field game link closed.");
            }
            finally
            {
                if (!ReferenceEquals(stream, raw)) await stream.DisposeAsync();
            }
        }
    }

    private async Task ReceiveInputsAsync(LinkSession session, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            var packet = await ReadPacketAsync(session.Stream, token);
            if (packet is null) return;
            var packetId = PacketHeader.ReadId(packet);
            if (packetId == (ushort)InternalFieldPacketId.LinkPing)
            {
                var ping = MemoryPackSerializer.Deserialize<LinkPing>(packet);
                if (ping is not null) await session.SendAsync(new LinkPong { Sequence = ping.Sequence }, InternalFieldPacketId.LinkPong, token);
                continue;
            }
            if (packetId == (ushort)InternalFieldPacketId.ForwardMoveInput)
            {
                var forwarded = MemoryPackSerializer.Deserialize<ForwardMoveInput>(packet);
                if (forwarded is null || forwarded.RouteEpoch <= 0 || !Guid.TryParseExact(forwarded.AdmissionId, "N", out _)) continue;
                // 큐에 넣고 바로 다음 패킷을 읽는다. 여기서 기다리면 한 맵의 입력 처리량이
                // 게임 루프 주기(초당 20건)에 묶인다(docs/performance-baseline.md 4.1).
                _runtime.QueueMove(session.GatewayInstanceId, forwarded.SessionId, forwarded.AdmissionId, forwarded.RouteEpoch, forwarded.Input);
                continue;
            }
            if (packetId == (ushort)InternalFieldPacketId.ForwardClientPacket)
            {
                var forwarded = MemoryPackSerializer.Deserialize<ForwardClientPacket>(packet);
                if (forwarded is null || forwarded.RouteEpoch <= 0 || !Guid.TryParseExact(forwarded.AdmissionId, "N", out _)) continue;
                // 전투·장비 요청은 DB 왕복이 섞여 있어 더더욱 수신 루프를 붙잡아서는 안 된다.
                _ = HandleClientPacketAsync(session, forwarded, token);
                continue;
            }
            return;
        }
    }

    private async Task HandleClientPacketAsync(LinkSession session, ForwardClientPacket forwarded, CancellationToken token)
    {
        try
        {
            await _runtime.QueueClientPacketAsync(session.GatewayInstanceId, forwarded.SessionId, forwarded.AdmissionId,
                forwarded.RouteEpoch, forwarded.PublicPacket, token);
        }
        catch (OperationCanceledException) { }
        catch (Exception exception)
        {
            // 이 요청 하나가 실패했을 뿐이므로 링크는 살려 둔다. 대신 조용히 사라지게는 두지 않는다(F03).
            _logger.LogWarning(exception, "Client packet handling failed. Admission={AdmissionId}", forwarded.AdmissionId);
        }
    }

    /// <summary>
    /// Field가 만들어 둔 것을 Gateway로 내보낸다. 시야 계산과 직렬화는 이미 게임 루프가 끝냈으므로
    /// 여기서는 큐를 비우기만 한다(N02·N03). 게임 루프 왕복은 주기마다 한 번뿐이다.
    /// </summary>
    private async Task SendOutboundAsync(LinkSession session, CancellationToken token)
    {
        using var timer = new PeriodicTimer(FieldWorld.TickPeriod);
        while (await timer.WaitForNextTickAsync(token))
        {
            var outbound = await _runtime.TakeOutboundAsync(session.GatewayInstanceId, token);
            foreach (var transfer in outbound.Transfers)
                await session.SendAsync(transfer, InternalFieldPacketId.FieldTransferRequest, token);
            foreach (var routed in outbound.Packets)
                await session.SendAsync(new ForwardPublicPacket
                {
                    SessionId = routed.SessionId,
                    AdmissionId = routed.AdmissionId,
                    RouteEpoch = routed.RouteEpoch,
                    PublicPacket = routed.Packet,
                }, InternalFieldPacketId.ForwardPublicPacket, token);
        }
    }

    private int[] ServedMaps() => _options.ServedMapIds.Count == 0 ? [_options.MapId] : _options.ServedMapIds.ToArray();
    private static async Task<byte[]?> ReadPacketAsync(Stream stream, CancellationToken token)
    {
        var header = new byte[PacketHeader.Size]; await ReadExactAsync(stream, header, token);
        var size = BitConverter.ToUInt16(header, PacketHeader.MemoryPackStartPos); if (size < PacketHeader.Size || size > PacketHeader.MaxFrameSize) throw new InvalidDataException();
        var packet = new byte[size]; Buffer.BlockCopy(header, 0, packet, 0, header.Length); await ReadExactAsync(stream, packet.AsMemory(PacketHeader.Size), token); return packet;
    }
    private static async Task ReadExactAsync(Stream stream, Memory<byte> buffer, CancellationToken token) { var offset = 0; while (offset < buffer.Length) { var count = await stream.ReadAsync(buffer[offset..], token); if (count == 0) throw new IOException(); offset += count; } }
    private static async Task IgnoreCancellationAsync(Task task) { try { await task; } catch (OperationCanceledException) { } }

    private sealed class LinkSession(Stream stream, string gatewayInstanceId)
    {
        private readonly SemaphoreSlim _sendLock = new(1, 1);
        public Stream Stream { get; } = stream;
        public string GatewayInstanceId { get; } = gatewayInstanceId;
        public async Task SendAsync<T>(T message, InternalFieldPacketId id, CancellationToken token) where T : PacketBase
        {
            var packet = MemoryPackSerializer.Serialize(message); PacketHeader.Write(packet, PacketId.MoveInput); PacketHeader.WriteId(packet, (ushort)id);
            await _sendLock.WaitAsync(token); try { await Stream.WriteAsync(packet, token); } finally { _sendLock.Release(); }
        }
    }
}
