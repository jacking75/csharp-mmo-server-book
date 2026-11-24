using System.Net.Sockets;
using SharedProtocol;

/// <summary>
/// Gateway 로 붙은 연결 하나. 손교환을 끝내고 봉인을 넣고 뺀다.
///
/// 검증이 실제 클라이언트와 <b>같은 경로</b>를 밟아야 의미가 있다. 여기만 평문으로 두면
/// "암호화를 켠 서버"를 시험한 것이 아니라 "암호화를 끈 서버"를 시험한 것이 된다.
/// </summary>
sealed class GatewayLink : IAsyncDisposable
{
    private readonly NetworkStream _stream;
    private readonly ClientLinkCipher? _cipher;

    private GatewayLink(NetworkStream stream, ClientLinkCipher? cipher)
    {
        _stream = stream;
        _cipher = cipher;
    }

    /// <summary>고정할 Gateway 인증서 지문. 비어 있으면 손교환을 하지 않고 평문으로 붙는다.</summary>
    public static string ServerThumbprint { get; set; } = string.Empty;

    public static async Task<GatewayLink> OpenAsync(TcpClient client, CancellationToken token)
    {
        var stream = client.GetStream();
        return new GatewayLink(stream, await ClientLinkClient.HandshakeAsync(stream, ServerThumbprint, token));
    }

    public async Task SendAsync(byte[] packet, CancellationToken token)
        => await _stream.WriteAsync(_cipher is { } cipher ? cipher.Seal(packet) : packet, token);

    public async Task<byte[]> ReceiveAsync(CancellationToken token)
    {
        var header = new byte[PacketHeader.Size];
        await ReadExactlyAsync(header, token);
        var size = BitConverter.ToUInt16(header, PacketHeader.MemoryPackStartPos);
        if (size is < PacketHeader.Size or > SecureFrame.MaxSize)
        {
            throw new InvalidOperationException("Gateway returned an invalid frame length.");
        }

        var packet = new byte[size];
        Buffer.BlockCopy(header, 0, packet, 0, PacketHeader.Size);
        await ReadExactlyAsync(packet.AsMemory(PacketHeader.Size), token);
        if (_cipher is { } cipher && !cipher.TryOpen(packet, out packet))
        {
            throw new InvalidOperationException("Gateway frame failed authentication.");
        }

        return packet;
    }

    public ValueTask DisposeAsync()
    {
        _cipher?.Dispose();
        _stream.Dispose();
        return ValueTask.CompletedTask;
    }

    private async Task ReadExactlyAsync(Memory<byte> buffer, CancellationToken token)
    {
        var offset = 0;
        while (offset < buffer.Length)
        {
            var read = await _stream.ReadAsync(buffer[offset..], token);
            if (read == 0)
            {
                throw new IOException("Gateway closed the connection.");
            }

            offset += read;
        }
    }
}
