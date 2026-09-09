using System.Net;
using System.Net.Sockets;
using MemoryPack;
using SharedProtocol;
using SharedWorld;
using FieldServer.Infrastructure;
using FieldServer.World;

namespace FieldServer.Networking;

public sealed class FieldGameServer(FieldOptions options, FieldRuntime runtime, FieldMetrics metrics, IConfiguration configuration, ILogger<FieldGameServer> logger) : BackgroundService
{
    private readonly FieldOptions _options = options;
    private readonly FieldRuntime _runtime = runtime;
    private readonly FieldMetrics _metrics = metrics;
    private readonly string _internalKey = configuration["Field:InternalKey"] ?? string.Empty;
    private readonly ILogger<FieldGameServer> _logger = logger;
    private readonly string _instanceId = Guid.NewGuid().ToString("N");

    protected override async Task ExecuteAsync(CancellationToken token)
    {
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
        using (var stream = client.GetStream())
        {
            try
            {
                var helloPacket = await ReadPacketAsync(stream, token);
                var hello = helloPacket is null || PacketHeader.ReadId(helloPacket) != (ushort)InternalFieldPacketId.GatewayHello ? null : MemoryPackSerializer.Deserialize<GatewayHello>(helloPacket);
                if (hello is null || hello.ProtocolVersion != 1 || hello.WorldId != _options.WorldId || hello.MapDataVersion != MapCatalog.MapDataVersion
                    || !string.Equals(hello.InternalKey, _internalKey, StringComparison.Ordinal) || !Guid.TryParseExact(hello.GatewayInstanceId, "N", out _)) return;
                var session = new LinkSession(stream, hello.GatewayInstanceId);
                await session.SendAsync(new FieldHello { Result = 0, FieldInstanceId = _instanceId, WorldId = _options.WorldId, ServedMapIds = ServedMaps() }, InternalFieldPacketId.FieldHello, token);
                using var snapshotCancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
                var snapshotTask = SendSnapshotsAsync(session, snapshotCancellation.Token);
                await ReceiveInputsAsync(session, token);
                snapshotCancellation.Cancel();
                await IgnoreCancellationAsync(snapshotTask);
            }
            catch (Exception exception) when (exception is IOException or SocketException or InvalidDataException or OperationCanceledException)
            {
                _logger.LogDebug(exception, "Field game link closed.");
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
                await _runtime.QueueMoveAsync(session.GatewayInstanceId, forwarded.SessionId, forwarded.AdmissionId, forwarded.RouteEpoch, forwarded.Input, token);
                continue;
            }
            if (packetId == (ushort)InternalFieldPacketId.ForwardClientPacket)
            {
                var forwarded = MemoryPackSerializer.Deserialize<ForwardClientPacket>(packet);
                if (forwarded is null || forwarded.RouteEpoch <= 0 || !Guid.TryParseExact(forwarded.AdmissionId, "N", out _)) continue;
                await _runtime.QueueClientPacketAsync(session.GatewayInstanceId, forwarded.SessionId, forwarded.AdmissionId,
                    forwarded.RouteEpoch, forwarded.PublicPacket, token);
                continue;
            }
            return;
        }
    }

    private async Task SendSnapshotsAsync(LinkSession session, CancellationToken token)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(100));
        long tick = 0;
        while (await timer.WaitForNextTickAsync(token))
        {
            foreach (var transfer in await _runtime.TakeTransfersAsync(session.GatewayInstanceId, token))
                await session.SendAsync(transfer, InternalFieldPacketId.FieldTransferRequest, token);
            foreach (var routed in await _runtime.TakePublicPacketsAsync(session.GatewayInstanceId, token))
                await session.SendAsync(new ForwardPublicPacket
                {
                    SessionId = routed.SessionId,
                    AdmissionId = routed.AdmissionId,
                    RouteEpoch = routed.RouteEpoch,
                    PublicPacket = routed.Packet,
                }, InternalFieldPacketId.ForwardPublicPacket, token);
            var snapshots = await _runtime.GetSnapshotsAsync(session.GatewayInstanceId, token);
            foreach (var routed in snapshots)
            {
                var snapshot = routed.Snapshot;
                snapshot.ServerTick = ++tick;
                var publicPacket = MemoryPackSerializer.Serialize(snapshot);
                PacketHeader.Write(publicPacket, PacketId.WorldSnapshot);
                if (publicPacket.Length > 7000) throw new InvalidDataException("World snapshot is too large.");
                _metrics.SnapshotSent(publicPacket.Length);
                await session.SendAsync(new ForwardPublicPacket { SessionId = routed.SessionId, AdmissionId = routed.AdmissionId, RouteEpoch = routed.RouteEpoch, PublicPacket = publicPacket }, InternalFieldPacketId.ForwardPublicPacket, token);
            }
        }
    }

    private int[] ServedMaps() => _options.ServedMapIds.Count == 0 ? [_options.MapId] : _options.ServedMapIds.ToArray();
    private static async Task<byte[]?> ReadPacketAsync(NetworkStream stream, CancellationToken token)
    {
        var header = new byte[PacketHeader.Size]; await ReadExactAsync(stream, header, token);
        var size = BitConverter.ToUInt16(header, PacketHeader.MemoryPackStartPos); if (size < PacketHeader.Size || size > PacketHeader.MaxFrameSize) throw new InvalidDataException();
        var packet = new byte[size]; Buffer.BlockCopy(header, 0, packet, 0, header.Length); await ReadExactAsync(stream, packet.AsMemory(PacketHeader.Size), token); return packet;
    }
    private static async Task ReadExactAsync(NetworkStream stream, Memory<byte> buffer, CancellationToken token) { var offset = 0; while (offset < buffer.Length) { var count = await stream.ReadAsync(buffer[offset..], token); if (count == 0) throw new IOException(); offset += count; } }
    private static async Task IgnoreCancellationAsync(Task task) { try { await task; } catch (OperationCanceledException) { } }

    private sealed class LinkSession(NetworkStream stream, string gatewayInstanceId)
    {
        private readonly SemaphoreSlim _sendLock = new(1, 1);
        public NetworkStream Stream { get; } = stream;
        public string GatewayInstanceId { get; } = gatewayInstanceId;
        public async Task SendAsync<T>(T message, InternalFieldPacketId id, CancellationToken token) where T : PacketBase
        {
            var packet = MemoryPackSerializer.Serialize(message); PacketHeader.Write(packet, PacketId.MoveInput); PacketHeader.WriteId(packet, (ushort)id);
            await _sendLock.WaitAsync(token); try { await Stream.WriteAsync(packet, token); } finally { _sendLock.Release(); }
        }
    }
}
