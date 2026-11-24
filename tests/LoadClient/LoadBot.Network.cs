using System.Net.Sockets;
using MemoryPack;
using SharedProtocol;

// TCP 프레임 읽기·쓰기. 손교환을 했으면 봉인하고 연다.
sealed partial class LoadBot
{
    private async Task SendAsync<T>(T message, PacketId packetId, CancellationToken token) where T : PacketBase
    {
        var packet = MemoryPackSerializer.Serialize(message);
        PacketHeader.Write(packet, packetId);
        await _stream!.WriteAsync(Seal(packet), token);
    }

    private async Task<byte[]> ReadPacketAsync(NetworkStream stream, CancellationToken token)
    {
        var header = new byte[PacketHeader.Size];
        await ReadExactlyAsync(stream, header, token);

        var size = BitConverter.ToUInt16(header, PacketHeader.MemoryPackStartPos);
        // 봉인된 프레임은 안쪽보다 헤더와 인증 태그만큼 길다.
        if (size is < PacketHeader.Size || size > SecureFrame.MaxSize)
        {
            throw new InvalidOperationException("Gateway returned an invalid frame length.");
        }

        var packet = new byte[size];
        Buffer.BlockCopy(header, 0, packet, 0, PacketHeader.Size);
        await ReadExactlyAsync(stream, packet.AsMemory(PacketHeader.Size), token);

        if (_cipher is { } cipher && !cipher.TryOpen(packet, out packet))
        {
            throw new InvalidOperationException("Gateway frame failed authentication.");
        }

        return packet;
    }

    /// <summary>봉인이 걸려 있으면 봉인해서, 아니면 그대로 보낸다.</summary>
    private byte[] Seal(byte[] packet) => _cipher is { } cipher ? cipher.Seal(packet) : packet;

    private static async Task ReadExactlyAsync(NetworkStream stream, Memory<byte> buffer, CancellationToken token)
    {
        var offset = 0;
        while (offset < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer[offset..], token);
            if (read == 0)
            {
                throw new IOException("Gateway closed the connection.");
            }

            offset += read;
        }
    }
}
