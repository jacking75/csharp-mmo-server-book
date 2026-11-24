using System;
using System.Buffers;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using MemoryPack;

namespace SharedProtocol;

/// <summary>
/// 서버 간 링크 하나가 계속 되쓰는 송·수신 버퍼.
///
/// 예전에는 프레임마다 배열이 새로 생겼다. 보낼 때는 <c>MemoryPackSerializer.Serialize</c> 가 하나,
/// 받을 때는 헤더용 하나와 본문용 하나다. AOI 패킷이 시야 주기마다 세션 수만큼 오가므로
/// 접속자가 늘수록 초당 수천 개가 그대로 GC 로 갔다.
///
/// 링크의 송신은 자물쇠 하나로, 수신은 루프 하나로 이미 직렬화돼 있다. 그래서 링크마다 버퍼를
/// 하나씩 들고 되쓰면 정상 상태의 할당이 0이 된다. <b>돌려주는 메모리는 다음 호출 전까지만 유효하다</b> —
/// 프레임을 보관해야 하면 복사해야 한다.
///
/// 프레임 상한(<see cref="PacketHeader.MaxFrameSize"/>)이 8,192바이트라 처음부터 그만큼 잡는다.
/// </summary>
public sealed class PacketFrameBuffer : IBufferWriter<byte>
{
    private byte[] _buffer = new byte[PacketHeader.MaxFrameSize];
    private int _written;

    /// <summary>지금 버퍼에 들어 있는 프레임.</summary>
    public ReadOnlyMemory<byte> Frame => _buffer.AsMemory(0, _written);

    /// <summary>메시지를 프레임으로 만든다. 헤더의 길이·번호까지 새긴 상태로 돌려준다.</summary>
    public ReadOnlyMemory<byte> Write<T>(T message, ushort packetId) where T : PacketBase
    {
        if (!TryWrite(message, packetId, out var frame))
        {
            throw new ArgumentOutOfRangeException(nameof(message), "Packet size must be between the header size and 8192 bytes.");
        }

        return frame;
    }

    /// <summary>
    /// 프레임 상한을 넘으면 false 다. 넘친 것을 어떻게 할지는 부르는 쪽이 정한다 —
    /// 시야 패킷은 버리고 지표를 올리지만, 링크 제어 패킷은 그런 일이 있으면 안 되므로 던진다.
    /// </summary>
    public bool TryWrite<T>(T message, ushort packetId, out ReadOnlyMemory<byte> frame) where T : PacketBase
    {
        _written = 0;
        MemoryPackSerializer.Serialize(this, message);
        if (_written is < PacketHeader.Size or > PacketHeader.MaxFrameSize)
        {
            frame = default;
            return false;
        }

        var span = _buffer.AsSpan(0, _written);
        PacketHeader.Write(span, PacketId.MoveInput);
        PacketHeader.WriteId(span, packetId);

        frame = Frame;
        return true;
    }

    /// <summary>
    /// 손으로 짜는 프레임이 쓸 자리를 빌린다. 돌려준 Span 을 채우면 그대로 <see cref="Frame"/> 이 된다.
    /// 헤더까지 채우는 것은 부르는 쪽의 몫이다 — 배치를 아는 쪽이 한 번에 쓰는 편이 안전하다.
    /// </summary>
    public Span<byte> Reserve(int size)
    {
        if (size is < PacketHeader.Size or > PacketHeader.MaxFrameSize)
        {
            throw new ArgumentOutOfRangeException(nameof(size), "Packet size must be between the header size and 8192 bytes.");
        }

        _written = 0;
        Grow(size);
        _written = size;

        return _buffer.AsSpan(0, size);
    }

    /// <summary>
    /// 프레임 하나를 통째로 읽어 버퍼에 담는다. 스트림이 끝났으면 false 다.
    /// 길이가 규약을 벗어나면 <see cref="InvalidDataException"/> 을 던진다 — 프레이밍이 무너진 링크는 살릴 수 없다.
    /// </summary>
    public async Task<bool> ReadFrameAsync(Stream stream, CancellationToken token)
    {
        _written = 0;
        if (!await ReadExactAsync(stream, _buffer.AsMemory(0, PacketHeader.Size), token))
        {
            return false;
        }

        var size = PacketHeader.ReadTotalSize(_buffer);
        if (size < PacketHeader.Size || size > PacketHeader.MaxFrameSize)
        {
            throw new InvalidDataException("Link frame size is invalid.");
        }

        if (!await ReadExactAsync(stream, _buffer.AsMemory(PacketHeader.Size, size - PacketHeader.Size), token))
        {
            throw new IOException("Link closed mid-frame.");
        }

        _written = size;
        return true;
    }

    private static async Task<bool> ReadExactAsync(Stream stream, Memory<byte> buffer, CancellationToken token)
    {
        var offset = 0;
        while (offset < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer[offset..], token);
            if (read == 0)
            {
                return false;
            }

            offset += read;
        }

        return true;
    }

    public void Advance(int count) => _written += count;

    public Memory<byte> GetMemory(int sizeHint = 0)
    {
        Grow(sizeHint);
        return _buffer.AsMemory(_written);
    }

    public Span<byte> GetSpan(int sizeHint = 0)
    {
        Grow(sizeHint);
        return _buffer.AsSpan(_written);
    }

    // 상한을 넘는 프레임은 여기서 막지 않는다. PacketHeader.Write 가 예전과 똑같이 거절한다.
    private void Grow(int sizeHint)
    {
        var required = _written + Math.Max(sizeHint, 1);
        if (required <= _buffer.Length)
        {
            return;
        }

        Array.Resize(ref _buffer, Math.Max(required, _buffer.Length * 2));
    }
}
