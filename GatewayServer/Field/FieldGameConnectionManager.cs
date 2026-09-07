using System;
using System.Collections.Concurrent;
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

public sealed class FieldGameConnectionManager(GatewayOptions options, FieldRouteTable routes, FieldAdmissionProcessor admissions, ClientConnectionRegistry connections, ILogger<FieldGameConnectionManager> logger) : BackgroundService
{
    private readonly GatewayOptions _options = options;
    private readonly FieldRouteTable _routes = routes;
    private readonly FieldAdmissionProcessor _admissions = admissions;
    private readonly ClientConnectionRegistry _connections = connections;
    private readonly ILogger<FieldGameConnectionManager> _logger = logger;
    private readonly ConcurrentDictionary<int, Link> _links = new();

    public async Task<bool> ForwardMoveAsync(string sessionId, string admissionId, MoveInput input, CancellationToken token)
    {
        if (!_admissions.TryGetActiveUser(sessionId, admissionId, out var user) || !_links.TryGetValue(user.MapId, out var link)) return false;
        return await link.SendAsync(new ForwardMoveInput { SessionId = sessionId, AdmissionId = admissionId, RouteEpoch = 1, Input = input }, InternalFieldPacketId.ForwardMoveInput, token);
    }

    protected override Task ExecuteAsync(CancellationToken token)
        => Task.WhenAll(_routes.Routes.Select(route => RunLinkAsync(route, token)));

    private async Task RunLinkAsync(FieldRouteOptions route, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try
            {
                using var client = new TcpClient();
                await client.ConnectAsync(route.TcpHost, route.TcpPort, token);
                var link = new Link(client.GetStream());
                var hello = new GatewayHello { ProtocolVersion = 1, MapDataVersion = MapCatalog.MapDataVersion, GatewayInstanceId = _admissions.GatewayInstanceId, WorldId = _options.WorldId, InternalKey = _options.FieldInternalKey };
                if (!await link.SendAsync(hello, InternalFieldPacketId.GatewayHello, token) || !await ReceiveHelloAsync(link, route.MapId, token)) throw new IOException("Field hello was rejected.");
                _links[route.MapId] = link;
                await ReceiveLoopAsync(link, token);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { break; }
            catch (Exception exception) { _logger.LogWarning(exception, "Field game link disconnected. Map={MapId}", route.MapId); }
            finally { _links.TryRemove(route.MapId, out _); }
            try { await Task.Delay(TimeSpan.FromSeconds(1), token); } catch (OperationCanceledException) { break; }
        }
    }

    private async Task<bool> ReceiveHelloAsync(Link link, int mapId, CancellationToken token)
    {
        var packet = await ReadPacketAsync(link.Stream, token);
        var hello = packet is null || PacketHeader.ReadId(packet) != (ushort)InternalFieldPacketId.FieldHello ? null : MemoryPackSerializer.Deserialize<FieldHello>(packet);
        return hello is { Result: 0 } && hello.WorldId == _options.WorldId && hello.ServedMapIds.Contains(mapId);
    }

    private async Task ReceiveLoopAsync(Link link, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            var packet = await ReadPacketAsync(link.Stream, token);
            if (packet is null) return;
            if (PacketHeader.ReadId(packet) != (ushort)InternalFieldPacketId.ForwardPublicPacket) continue;
            var forwarded = MemoryPackSerializer.Deserialize<ForwardPublicPacket>(packet);
            if (forwarded is null || forwarded.PublicPacket.Length < PacketHeader.Size || forwarded.PublicPacket.Length > PacketHeader.MaxFrameSize
                || !_admissions.IsActive(forwarded.SessionId, forwarded.AdmissionId) || !_connections.IsConnected(forwarded.SessionId)) continue;
            var id = PacketHeader.ReadId(forwarded.PublicPacket);
            if (id is not ((ushort)PacketId.WorldSnapshot) and not ((ushort)PacketId.MapChanged)) continue;
            _connections.Send(forwarded.SessionId, forwarded.PublicPacket);
        }
    }

    private static async Task<byte[]> ReadPacketAsync(NetworkStream stream, CancellationToken token)
    {
        var header = new byte[PacketHeader.Size]; await ReadExactAsync(stream, header, token);
        var size = BitConverter.ToUInt16(header, PacketHeader.MemoryPackStartPos);
        if (size < PacketHeader.Size || size > PacketHeader.MaxFrameSize) throw new InvalidDataException("Field frame size is invalid.");
        var packet = new byte[size]; Buffer.BlockCopy(header, 0, packet, 0, header.Length); await ReadExactAsync(stream, packet.AsMemory(PacketHeader.Size), token); return packet;
    }
    private static async Task ReadExactAsync(NetworkStream stream, Memory<byte> buffer, CancellationToken token) { var offset = 0; while (offset < buffer.Length) { var read = await stream.ReadAsync(buffer[offset..], token); if (read == 0) throw new IOException("Field link closed."); offset += read; } }

    private sealed class Link(NetworkStream stream)
    {
        private readonly SemaphoreSlim _sendLock = new(1, 1);
        public NetworkStream Stream { get; } = stream;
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
