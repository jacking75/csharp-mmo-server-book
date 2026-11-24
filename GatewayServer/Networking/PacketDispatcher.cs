using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Threading;

using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

using GatewayServer.Protocol;
using SharedProtocol;

namespace GatewayServer.Networking;

// 수신 패킷을 세션 ID 해시로 샤드(전용 스레드 + 큐)에 배분해 처리한다.
// 같은 세션의 패킷은 항상 같은 스레드에서 순서대로 처리되므로, 세션 단위 상태는
// 잠금 없이 다룰 수 있다(세션 횡단 상태만 스레드 안전해야 한다).
// 위조/미등록 패킷 ID나 처리 중 예외는 해당 세션을 끊어 방어한다.
// Redis 처리 스레드는 조회 결과를 내부 패킷으로 해당 세션의 샤드에 되돌려 준다.
public sealed class PacketDispatcher
{
    private readonly BlockingCollection<NetworkPacket>[] _queues;
    private readonly Thread[] _threads;
    private readonly Dictionary<ushort, Action<NetworkPacket>> _handlers = new();
    private readonly ClientConnectionRegistry _connections;
    private readonly SessionRateLimiter _rateLimiter;
    private readonly int _queueSoftLimit;
    private readonly ILogger<PacketDispatcher> _logger;
    private readonly GatewayMetrics _metrics;

    public PacketDispatcher(
        IOptions<GatewayOptions> options,
        ClientConnectionRegistry connections,
        SessionRateLimiter rateLimiter,
        ILogger<PacketDispatcher> logger,
        GatewayMetrics metrics)
    {
        _connections = connections;
        _rateLimiter = rateLimiter;
        _logger = logger;
        _metrics = metrics;

        var count = options.Value.PacketThreadCount;
        if (count <= 0)
        {
            count = Environment.ProcessorCount;
        }

        _queueSoftLimit = options.Value.PacketQueueSoftLimit;
        if (_queueSoftLimit <= 0)
        {
            _queueSoftLimit = 10000;
        }

        _queues = new BlockingCollection<NetworkPacket>[count];
        _threads = new Thread[count];
        for (var i = 0; i < count; i++)
        {
            _queues[i] = new BlockingCollection<NetworkPacket>();
        }

        metrics.ObserveShardQueueDepth(ShardQueueDepths);
    }

    private IEnumerable<Measurement<int>> ShardQueueDepths()
    {
        for (var i = 0; i < _queues.Length; i++)
        {
            yield return new Measurement<int>(_queues[i].Count, new TagList { { "shard", i } });
        }
    }

    // 핸들러 등록은 Start() 이전에만 허용된다(이후 _handlers는 읽기 전용이라 잠금이 필요 없다).
    public void Map(PacketId id, Action<NetworkPacket> handler) => _handlers[(ushort)id] = handler;

    public void Map(InternalPacketId id, Action<NetworkPacket> handler) => _handlers[(ushort)id] = handler;

    public void Enqueue(NetworkPacket packet)
    {
        var sessionId = packet.SessionId;
        if (sessionId == null)
        {
            _logger.LogWarning("Dropping a packet without SessionId");
            return;
        }

        var queue = _queues[ShardOf(sessionId)];

        // 내부 패킷(해제 통지, 조회 결과)은 유실되면 상태 누수가 생기므로 제한하지 않는다.
        if (!packet.IsInternal && queue.Count >= _queueSoftLimit)
        {
            _logger.LogWarning("Packet queue saturated; closing session {SessionId}", sessionId);
            _connections.Close(sessionId);
            return;
        }

        queue.TryAdd(packet);
    }

    private int ShardOf(string sessionId)
        => (int)((uint)sessionId.GetHashCode() % (uint)_queues.Length);

    public void Start()
    {
        for (var i = 0; i < _threads.Length; i++)
        {
            var queue = _queues[i];
            _threads[i] = new Thread(() => Run(queue))
            {
                IsBackground = true,
                Name = $"PacketDispatcher-{i}",
            };
            _threads[i].Start();
        }
    }

    public void Stop()
    {
        foreach (var queue in _queues)
        {
            queue.CompleteAdding();
        }

        foreach (var thread in _threads)
        {
            thread?.Join();
        }
    }

    private void Run(BlockingCollection<NetworkPacket> queue)
    {
        foreach (var packet in queue.GetConsumingEnumerable())
        {
            try
            {
                var id = PacketHeader.ReadId(packet.Data);

                // 내부 전용 ID를 네트워크로 보낸 위조 패킷.
                if (!packet.IsInternal && id >= PacketIdRange.InternalStart)
                {
                    _logger.LogWarning("Forged internal-only packet. Id={PacketId} Session={SessionId}; closing", id, packet.SessionId);
                    _connections.Close(packet.SessionId);
                    continue;
                }

                // 유입 제한은 처리기 앞에서 본다. 여기서 버리면 Field 게임 루프와 DB까지 가는 비용이 아예 없다.
                if (!packet.IsInternal && !_rateLimiter.Allow(packet.SessionId, id))
                {
                    if (_rateLimiter.ShouldClose(packet.SessionId))
                    {
                        _connections.Close(packet.SessionId);
                    }

                    continue;
                }

                if (_handlers.TryGetValue(id, out var handler))
                {
                    handler(packet);
                    _metrics.PacketProcessed();
                    // 접속이 끊긴 세션의 버킷은 여기서 버린다. 처리기가 먼저 정리를 끝낸 뒤라야 안전하다.
                    if (id == (ushort)InternalPacketId.ClientDisconnected)
                    {
                        _rateLimiter.Forget(packet.SessionId);
                    }
                }
                else
                {
                    // 게이트웨이가 모르는 ID = 프로토콜 위반. 방치하지 않고 끊는다.
                    _logger.LogWarning("Packet without handler. Id={PacketId} Session={SessionId}; closing", id, packet.SessionId);
                    _connections.Close(packet.SessionId);
                }
            }
            catch (Exception ex)
            {
                // 예외가 난 세션은 처리 상태를 신뢰할 수 없다. 종료가 가장 안전한 복구다.
                _logger.LogError(ex, "Packet handling failed; closing session {SessionId}", packet.SessionId);
                _connections.Close(packet.SessionId);
            }
        }
    }
}
