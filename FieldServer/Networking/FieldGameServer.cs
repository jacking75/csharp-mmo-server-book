using System.Buffers;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using MemoryPack;
using SharedObservability;
using SharedProtocol;
using SharedWorld;
using FieldServer.Infrastructure;
using FieldServer.World;

namespace FieldServer.Networking;

public sealed class FieldGameServer(
    FieldOptions options, FieldRuntime runtime, InternalTlsOptions tls, InternalKeyRing acceptedKeys, ILogger<FieldGameServer> logger)
    : BackgroundService
{
    private readonly FieldOptions _options = options;
    private readonly FieldRuntime _runtime = runtime;
    private readonly InternalTlsOptions _tls = tls;
    // 게임 링크로 붙는 것은 Gateway 뿐이다. HTTP 경로와 같은 꾸러미를 본다.
    private readonly InternalKeyRing _acceptedKeys = acceptedKeys;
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
                ServeAsync(client, token).Observe(_logger, "field game link");
            }
        }
        finally
        {
            listener.Stop();
        }
    }

    private async Task ServeAsync(TcpClient client, CancellationToken token)
    {
        using (client)
        using (var raw = client.GetStream())
        {
            Stream stream = raw;
            try
            {
                if (_certificate is not null)
                {
                    stream = await InternalTls.AuthenticateServerAsync(raw, _certificate, token);
                }

                var session = new LinkSession(stream, string.Empty);
                if (!await AcceptHelloAsync(session, token))
                {
                    return;
                }

                await RunLinkAsync(session, token);
            }
            catch (Exception exception) when (exception is IOException or SocketException or InvalidDataException
                or OperationCanceledException or System.Security.Authentication.AuthenticationException)
            {
                _logger.LogDebug(exception, "Field game link closed.");
            }
            catch (Exception exception)
            {
                _logger.LogWarning(exception, "Field game link failed unexpectedly.");
            }
            finally
            {
                if (!ReferenceEquals(stream, raw))
                {
                    await stream.DisposeAsync();
                }
            }
        }
    }

    /// <summary>첫 프레임으로 Gateway 인사를 받아 검증하고 Field 인사로 답한다. 받아 줄 수 없는 링크면 false다.</summary>
    private async Task<bool> AcceptHelloAsync(LinkSession session, CancellationToken token)
    {
        if (!await session.Receive.ReadFrameAsync(session.Stream, token))
        {
            return false;
        }

        var hello = PacketHeader.ReadId(session.Receive.Frame.Span) != (ushort)InternalFieldPacketId.GatewayHello
            ? null : MemoryPackSerializer.Deserialize<GatewayHello>(session.Receive.Frame.Span);

        // 지형이 다른 두 서버가 같은 맵을 다루지 않게 링크를 닫는다. 원인을 알 수 있게 버전 불일치는 로그로 남긴다(키는 남기지 않는다).
        if (hello is not null && hello.MapDataVersion != MapCatalog.MapDataVersion)
        {
            _logger.LogError("Gateway link rejected: map data version mismatch. Gateway={GatewayVersion} Field={FieldVersion}",
                hello.MapDataVersion, MapCatalog.MapDataVersion);
        }

        if (hello is null || hello.ProtocolVersion != 1 || hello.WorldId != _options.WorldId
            || hello.MapDataVersion != MapCatalog.MapDataVersion
            || !_acceptedKeys.Matches("gateway", hello.InternalKey) || !Guid.TryParseExact(hello.GatewayInstanceId, "N", out _))
        {
            return false;
        }

        session.Attach(hello.GatewayInstanceId);
        await session.SendAsync(new FieldHello
        {
            Result = 0,
            FieldInstanceId = _instanceId,
            WorldId = _options.WorldId,
            ChannelId = _options.ChannelId,
            ServedMapIds = ServedMaps(),
        }, InternalFieldPacketId.FieldHello, token);
        return true;
    }

    /// <summary>인사를 마친 링크에서 송신 루프와 수신 루프를 함께 돌린다. 어느 한쪽이 끝나면 링크가 닫힌다.</summary>
    private async Task RunLinkAsync(LinkSession session, CancellationToken token)
    {
        using var snapshotCancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
        var snapshotTask = SendOutboundAsync(session, snapshotCancellation);

        // 송신이 실패하면 같은 토큰으로 수신도 멈춰 링크가 닫힌다 — 핑만 받고 침묵하는 링크로 두지 않는다.
        await ReceiveInputsAsync(session, snapshotCancellation.Token);

        snapshotCancellation.Cancel();
        await IgnoreCancellationAsync(snapshotTask);
    }

    private async Task ReceiveInputsAsync(LinkSession session, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            if (!await session.Receive.ReadFrameAsync(session.Stream, token))
            {
                return;
            }

            // 프레임은 링크가 되쓰는 버퍼에 그대로 있다. span 지역 변수를 두면 await 를 건너뛸 수 없으므로
            // 쓰는 자리마다 버퍼에서 다시 꺼낸다.
            var packetId = PacketHeader.ReadId(session.Receive.Frame.Span);
            if (packetId == (ushort)InternalFieldPacketId.LinkPing)
            {
                var ping = MemoryPackSerializer.Deserialize<LinkPing>(session.Receive.Frame.Span);
                if (ping is not null)
                {
                    await session.SendAsync(new LinkPong { Sequence = ping.Sequence }, InternalFieldPacketId.LinkPong, token);
                }

                continue;
            }

            if (packetId == (ushort)InternalFieldPacketId.ForwardMoveInput)
            {
                var forwarded = MemoryPackSerializer.Deserialize<ForwardMoveInput>(session.Receive.Frame.Span);
                if (forwarded is null || forwarded.RouteEpoch <= 0 || !Guid.TryParseExact(forwarded.AdmissionId, "N", out _))
                {
                    continue;
                }

                // 로직 큐에 넣고 바로 다음 패킷을 읽는다. 처리는 로직 스레드가 들어오는 즉시 한다.
                _runtime.QueueMove(
                    session.GatewayInstanceId, forwarded.SessionId, forwarded.AdmissionId, forwarded.RouteEpoch, forwarded.Input);
                continue;
            }

            if (packetId == (ushort)InternalFieldPacketId.ForwardClientPacket)
            {
                var forwarded = MemoryPackSerializer.Deserialize<ForwardClientPacket>(session.Receive.Frame.Span);
                if (forwarded is null || forwarded.RouteEpoch <= 0 || !Guid.TryParseExact(forwarded.AdmissionId, "N", out _))
                {
                    continue;
                }

                // 전투·장비 요청도 마찬가지다. DB 왕복은 로직 스레드가 DB 스레드에 맡기므로 수신 루프는 결과를 기다리지 않는다.
                _runtime.QueueClientPacket(
                    session.GatewayInstanceId, forwarded.SessionId, forwarded.AdmissionId, forwarded.RouteEpoch, forwarded.PublicPacket);
                continue;
            }

            return;
        }
    }

    /// <summary>
    /// Field가 만들어 둔 것을 Gateway로 내보낸다. 시야 계산과 직렬화는 이미 로직 스레드가 끝냈으므로 여기서는 큐를 비우기만 한다.
    /// 주기를 두지 않는다 — 로직 스레드가 보낼 것을 만들면 신호(<see cref="FieldRuntime.OutboundReady"/>)를 켜고, 이 루프는 그 즉시 가져가 보낸다.
    /// 앞 묶음을 다 보낸 뒤에야 다음 묶음을 가져가므로, 느린 링크에서는 패킷이 Field 큐에 남아 세션별 상한(시야 갱신 건너뛰기)이 작동한다.
    /// </summary>
    private async Task SendOutboundAsync(LinkSession session, CancellationTokenSource linkCancellation)
    {
        var token = linkCancellation.Token;
        try
        {
            while (!token.IsCancellationRequested)
            {
                // 가져가기 전에 신호를 잡는다. 가져간 뒤에 잡으면 그 사이에 쌓인 패킷의 신호를 놓쳐 다음 신호까지 늦는다.
                var ready = _runtime.OutboundReady;
                var outbound = await _runtime.TakeOutboundAsync(session.GatewayInstanceId, token);

                foreach (var transfer in outbound.Transfers)
                {
                    await session.SendAsync(transfer, InternalFieldPacketId.FieldTransferRequest, token);
                }

                foreach (var routed in outbound.Packets)
                {
                    await session.SendForwardAsync(routed, token);
                }

                await ready.WaitAsync(token);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception exception)
        {
            // 송신이 멈추면 Gateway는 아무것도 못 받는다. 링크를 닫아 Gateway가 다시 연결하게 한다.
            _logger.LogWarning(exception, "Field game link send loop failed; closing the link. Gateway={GatewayInstanceId}",
                session.GatewayInstanceId);
            linkCancellation.Cancel();
        }
    }

    private int[] ServedMaps() => _options.ServedMapIds.Count == 0 ? [_options.MapId] : _options.ServedMapIds.ToArray();

    private static async Task IgnoreCancellationAsync(Task task)
    {
        try
        {
            await task;
        }
        catch (OperationCanceledException) { }
    }

    private sealed class LinkSession(Stream stream, string gatewayInstanceId)
    {
        private readonly SemaphoreSlim _sendLock = new(1, 1);
        // 링크마다 하나씩 두고 계속 되쓴다. 송신은 자물쇠가, 수신은 루프 하나가 순서를 보장한다.
        private readonly PacketFrameBuffer _send = new();

        public PacketFrameBuffer Receive { get; } = new();
        public Stream Stream { get; } = stream;
        public string GatewayInstanceId { get; private set; } = gatewayInstanceId;

        public void Attach(string instanceId) => GatewayInstanceId = instanceId;

        public async Task SendAsync<T>(T message, InternalFieldPacketId id, CancellationToken token) where T : PacketBase
        {
            // 직렬화를 자물쇠 안에서 한다. 버퍼가 하나뿐이라 만드는 동안 남이 끼어들면 안 된다.
            await _sendLock.WaitAsync(token);
            try
            {
                await Stream.WriteAsync(_send.Write(message, (ushort)id), token);
            }
            finally
            {
                _sendLock.Release();
            }
        }

        /// <summary>
        /// 클라이언트 패킷을 Gateway 로 넘긴다. 프레임을 손으로 짜므로 빌린 버퍼의 남는 부분이 나가지 않는다.
        /// 프레임을 다 쓴 뒤 버퍼를 곧바로 풀에 돌려준다 — 여기가 그 버퍼의 마지막 사용처다.
        /// </summary>
        public async Task SendForwardAsync(RoutedPublicPacket routed, CancellationToken token)
        {
            await _sendLock.WaitAsync(token);
            try
            {
                var size = ForwardPublicFrame.FrameSize(ForwardPublicFrame.SessionIdByteCount(routed.SessionId), routed.Length);
                ForwardPublicFrame.Write(_send.Reserve(size), routed.SessionId, routed.AdmissionId, routed.RouteEpoch,
                    routed.Buffer.AsSpan(0, routed.Length));
                await Stream.WriteAsync(_send.Frame, token);
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(routed.Buffer);
                _sendLock.Release();
            }
        }
    }
}
