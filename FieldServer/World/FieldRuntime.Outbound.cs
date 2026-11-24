using SharedObservability;
using SharedProtocol;
using System.Buffers;

namespace FieldServer.World;

// ---- Gateway 로 내보낼 큐 ------------------------------------------------------------
// 로직 스레드가 전이 요청과 클라이언트 패킷을 쌓고, Gateway 링크가 자기 몫을 가져간다.
public sealed partial class FieldRuntime
{
    /// <summary>
    /// 보낼 것이 생기면 완료되는 신호. 링크는 가져가기 <b>전에</b> 이것을 잡아 두고, 가져간 것을 다 보낸 뒤 기다린다 —
    /// 가져간 뒤에 잡으면 그 사이에 쌓인 패킷의 신호를 놓친다.
    /// </summary>
    public Task OutboundReady => Volatile.Read(ref _outboundReady).Task;

    /// <summary>
    /// 링크가 내보낼 것을 로직 스레드 왕복 한 번으로 모두 가져간다. 로직 스레드는 이 요청을 들어오는 즉시 처리한다.
    /// 링크는 <see cref="OutboundReady"/> 신호를 받으면 이것을 부른다.
    /// </summary>
    public Task<FieldOutbound> TakeOutboundAsync(string gatewayInstanceId, CancellationToken token)
        => OnLoopAsync(() => new FieldOutbound(TakeTransfers(gatewayInstanceId), TakePublicPackets(gatewayInstanceId)), token);

    private FieldTransferRequest[] TakeTransfers(string gatewayInstanceId)
    {
        var now = _time.GetTimestamp();
        var result = new List<FieldTransferRequest>();
        var deferred = new List<(FieldTransferRequest Request, long EnqueuedAt)>();
        var dropped = 0;

        while (_transferRequests.TryDequeue(out var queued))
        {
            if (queued.Request.SessionId.Length > 0 && _world.TryGet(queued.Request.AdmissionId, out var player)
                && player.Admission.GatewayInstanceId == gatewayInstanceId)
            {
                result.Add(queued.Request);
            }
            else if (_time.GetElapsedTime(queued.EnqueuedAt, now) <= DeferredItemLifetime)
            {
                deferred.Add(queued);
            }
            else
            {
                dropped++;
                // 요청을 버렸는데 전이 중 표시를 남기면 아무도 끄지 않아 캐릭터가 그 자리에서 얼어붙는다.
                if (_world.TryGet(queued.Request.AdmissionId, out var waiting))
                {
                    CancelPlayerTransfer(waiting);
                }
            }
        }

        foreach (var queued in deferred)
        {
            _transferRequests.Enqueue(queued);
        }

        ReportDropped("transfer request", dropped);
        return result.ToArray();
    }

    private RoutedPublicPacket[] TakePublicPackets(string gatewayInstanceId)
    {
        var now = _time.GetTimestamp();
        var result = new List<RoutedPublicPacket>();
        var deferred = new List<RoutedPublicPacket>();
        var dropped = 0;

        while (_publicPackets.TryDequeue(out var packet))
        {
            if (packet.GatewayInstanceId == gatewayInstanceId)
            {
                result.Add(packet);
                ReleasePending(packet.AdmissionId);
            }
            else if (_time.GetElapsedTime(packet.EnqueuedAt, now) <= DeferredItemLifetime)
            {
                deferred.Add(packet);
            }
            // 버리는 패킷의 버퍼는 여기서 반납한다. 보내는 쪽까지 가지 못하므로 그쪽 반납 경로를 타지 않는다.
            else
            {
                dropped++;
                ReleasePending(packet.AdmissionId);
                ArrayPool<byte>.Shared.Return(packet.Buffer);
            }
        }

        foreach (var packet in deferred)
        {
            _publicPackets.Enqueue(packet);
        }

        ReportDropped("public packet", dropped);
        return result.ToArray();
    }

    // 주인 Gateway가 영구 이탈하면 그 항목은 아무도 가져가지 않는다. 수명이 지난 것은 버려야 큐가 영원히 순환하지 않는다.
    private void ReportDropped(string queue, int count)
    {
        if (count == 0)
        {
            return;
        }

        _metrics.QueueDropped(queue, count);
        _logger.LogWarning("Field dropped orphaned queue items. Queue={Queue} Count={Count} Total={Total}",
            queue, count, Interlocked.Add(ref _droppedQueueItems, count));
    }

    private void ReportRejected(string queue)
    {
        _metrics.QueueRejected(queue);
        var total = Interlocked.Increment(ref _rejectedQueueItems);

        // 가득 찬 큐는 거절이 초당 수백 번 일어난다. 줄마다 경고를 남기면 로그가 부하가 되므로 큐마다 10초에 한 줄이다.
        // 전체 수는 field_queue_rejected_total이 센다.
        if (LogThrottle.Shared.TryPass($"field-queue-full:{queue}", out var suppressed))
        {
            _logger.LogWarning("Field queue is full. Queue={Queue} Total={Total} Suppressed={Suppressed}", queue, total, suppressed);
        }
    }

    private void SignalOutbound()
    {
        if (!_outboundQueued)
        {
            return;
        }

        _outboundQueued = false;
        Interlocked.Exchange(ref _outboundReady, new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously))
            .TrySetResult();
    }

    private void QueueTransfer(FieldTransferRequest request)
    {
        _transferRequests.Enqueue((request, _time.GetTimestamp()));
        _outboundQueued = true;
    }

    bool IAoiPacketSink.QueueAoiPacket<T>(PlayerState viewer, T message, PacketId id) => QueuePublic(viewer, message, id);

    /// <summary>큐에 실었으면 true. 상한·프레임 크기로 버렸으면 false.</summary>
    private bool QueuePublic<T>(PlayerState player, T message, PacketId packetId) where T : PacketBase
    {
        if (_publicPackets.Count >= MaxPendingPublicPackets)
        {
            ReportRejected("public packet");
            return false;
        }

        // 프레임 상한을 넘는 패킷은 버린다. 예전에는 여기서 예외가 나 그 맵의 링크 전체가 끊겼다.
        // 나눠 보내는 것은 만드는 쪽(AoiPublisher)의 몫이고, 여기는 그것이 실패했을 때의 마지막 방어선이다.
        if (!_publicFrame.TryWrite(message, (ushort)packetId, out var frame))
        {
            _metrics.PacketOversized();
            _logger.LogError("Dropped an oversized packet. Id={PacketId}", packetId);
            return false;
        }

        // 직렬화 버퍼는 로직 스레드 하나만 쓰므로 계속 되쓰고, 큐에 실을 사본만 풀에서 빌린다.
        // 빌린 배열은 요청한 길이보다 클 수 있어 길이를 함께 들고 다닌다 — 링크로는 그 길이만 나간다.
        var buffer = ArrayPool<byte>.Shared.Rent(frame.Length);
        frame.Span.CopyTo(buffer);
        _metrics.SnapshotSent(frame.Length);

        var admissionId = player.Admission.AdmissionId;
        _pendingBySession[admissionId] = _pendingBySession.GetValueOrDefault(admissionId) + 1;
        _publicPackets.Enqueue(new RoutedPublicPacket(player.Admission.GatewayInstanceId, player.Admission.SessionId,
            admissionId, player.RouteEpoch, buffer, frame.Length, _time.GetTimestamp()));
        _outboundQueued = true;
        return true;
    }

    private void ReleasePending(string admissionId)
    {
        if (!_pendingBySession.TryGetValue(admissionId, out var pending))
        {
            return;
        }

        if (pending <= 1)
        {
            _pendingBySession.Remove(admissionId);
        }
        else
        {
            _pendingBySession[admissionId] = pending - 1;
        }
    }
}
