using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using MemoryPack;
using Microsoft.Extensions.Logging;
using SharedObservability;
using SharedProtocol;
using SharedWorld;

namespace GatewayServer.Field;

// Field 하나와의 링크: 접속·인사·수신 루프·핑 루프.
public sealed partial class FieldGameConnectionManager
{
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

    private async Task RunLinkAsync(FieldRouteOptions route, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try
            {
                await ServeLinkAsync(route, token);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                _logger.LogWarning(exception, "Field game link disconnected. Map={MapId} Channel={ChannelId}",
                    route.MapId, route.ChannelId);
            }
            finally
            {
                _links.TryRemove((route.MapId, route.ChannelId), out _);
                _admissions.CloseChannel(route.MapId, route.ChannelId);
            }

            try
            {
                await Task.Delay(TimeSpan.FromSeconds(1), token);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    /// <summary>Field 에 붙어 인사를 나누고, 수신이나 핑 중 하나가 끝날 때까지 링크를 돌린다.</summary>
    private async Task ServeLinkAsync(FieldRouteOptions route, CancellationToken token)
    {
        using var client = new TcpClient();
        await client.ConnectAsync(route.TcpHost, route.TcpPort, token);

        // TLS를 켰으면 지문이 맞는 Field 하나만 통과한다. 내부망이라도 평문으로 두면
        // 그 안에 들어온 누구든 이동·전투 패킷을 읽고 끼워 넣을 수 있다.
        var stream = _tls.Enabled
            ? await InternalTls.AuthenticateClientAsync(client.GetStream(), route.TcpHost, _tls.Thumbprint, token)
            : client.GetStream();
        var link = new Link(stream, _time);
        var hello = new GatewayHello
        {
            ProtocolVersion = 1,
            MapDataVersion = MapCatalog.MapDataVersion,
            GatewayInstanceId = _admissions.GatewayInstanceId,
            WorldId = _options.WorldId,
            InternalKey = _options.FieldInternalKey,
        };
        if (!await link.SendAsync(hello, InternalFieldPacketId.GatewayHello, token) || !await ReceiveHelloAsync(link, route, token))
        {
            throw new IOException("Field hello was rejected.");
        }

        _links[(route.MapId, route.ChannelId)] = link;

        using var linkCancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
        var receive = ReceiveLoopAsync(link, linkCancellation.Token);
        var ping = PingLoopAsync(link, linkCancellation.Token);
        var completed = await Task.WhenAny(receive, ping);
        linkCancellation.Cancel();
        await completed;
    }

    private async Task<bool> ReceiveHelloAsync(Link link, FieldRouteOptions route, CancellationToken token)
    {
        if (!await link.Receive.ReadFrameAsync(link.Stream, token))
        {
            return false;
        }

        var hello = PacketHeader.ReadId(link.Receive.Frame.Span) != (ushort)InternalFieldPacketId.FieldHello
            ? null : MemoryPackSerializer.Deserialize<FieldHello>(link.Receive.Frame.Span);

        // 채널까지 확인한다. 설정이 어긋나 다른 채널의 Field 에 붙으면 그 사실이 드러나지 않은 채
        // 입장만 계속 거절되므로, 붙는 순간에 막는다.
        return hello is { Result: 0 } && hello.WorldId == _options.WorldId && hello.ChannelId == route.ChannelId
            && hello.ServedMapIds.Contains(route.MapId);
    }

    private async Task ReceiveLoopAsync(Link link, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            if (!await link.Receive.ReadFrameAsync(link.Stream, token))
            {
                return;
            }

            var packetId = PacketHeader.ReadId(link.Receive.Frame.Span);
            if (packetId == (ushort)InternalFieldPacketId.LinkPong)
            {
                HandlePong(link);
                continue;
            }

            if (packetId == (ushort)InternalFieldPacketId.FieldTransferRequest)
            {
                HandleTransferRequest(link);
                continue;
            }

            if (packetId != (ushort)InternalFieldPacketId.ForwardPublicPacket)
            {
                continue;
            }

            ForwardToClient(link);
        }
    }

    private static void HandlePong(Link link)
    {
        var pong = MemoryPackSerializer.Deserialize<LinkPong>(link.Receive.Frame.Span);
        if (pong is not null)
        {
            link.ConfirmPong(pong.Sequence);
        }
    }

    private void HandleTransferRequest(Link link)
    {
        var transfer = MemoryPackSerializer.Deserialize<FieldTransferRequest>(link.Receive.Frame.Span);
        if (transfer is not null)
        {
            _admissions.TransferAsync(transfer, CancellationToken.None).Observe(_logger, "field transfer request handling");
        }
    }

    private void ForwardToClient(Link link)
    {
        // 전달 프레임은 MemoryPack 이 아니라 손으로 짠 배치다. 그래야 Field 가 빌린 버퍼의
        // 남는 부분을 링크로 내보내지 않는다 — 배치는 ForwardPublicFrame 한 곳에만 있다.
        if (!ForwardPublicFrame.TryRead(link.Receive.Frame.Span, out var forwarded))
        {
            return;
        }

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
            return;
        }

        if (!ForwardableToClient.Contains(PacketHeader.ReadId(forwarded.PublicPacket)))
        {
            return;
        }

        // 링크 수신 버퍼는 다음 프레임에서 되쓰이고 SuperSocketLite 의 송신은 비동기다.
        // 그래서 내보낼 바이트는 여기서 반드시 복사한다.
        _connections.Send(forwarded.SessionId, forwarded.PublicPacket.ToArray());
    }

    private async Task PingLoopAsync(Link link, CancellationToken token)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(5));
        while (await timer.WaitForNextTickAsync(token))
        {
            var sequence = link.NextPing();
            if (!await link.SendAsync(new LinkPing { Sequence = sequence }, InternalFieldPacketId.LinkPing, token)
                || link.PongAge > TimeSpan.FromSeconds(10))
            {
                throw new IOException("Field link ping timed out.");
            }
        }
    }
}
