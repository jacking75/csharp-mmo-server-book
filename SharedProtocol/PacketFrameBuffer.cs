using System;
using System.Buffers;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using MemoryPack;

namespace SharedProtocol;

/// <summary>
/// 서버 간 링크 하나가 계속 되쓰는 송·수신 버퍼(X04).
///
/// 예전에는 프레임마다 배열이 새로 생겼다. 보낼 때는 <c>MemoryPackSerializer.Serialize</c> 가 하나,
/// 받을 때는 헤더용 하나와 본문용 하나다. AOI 패킷이 시야 주기마다 세션 수만큼 오가므로
/// 200명이면 초당 수천 개가 그대로 GC 로 갔다(docs/performance-baseline.md).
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
        _written = 0;
        MemoryPackSerializer.Serialize(this, message);
        var frame = _buffer.AsSpan(0, _written);
        PacketHeader.Write(frame, PacketId.MoveInput);
        PacketHeader.WriteId(frame, packetId);
        return Frame;
    }

    /// <summary>
    /// 프레임 하나를 통째로 읽어 버퍼에 담는다. 스트림이 끝났으면 false 다.
    /// 길이가 규약을 벗어나면 <see cref="InvalidDataException"/> 을 던진다 — 프레이밍이 무너진 링크는 살릴 수 없다.
    /// </summary>
    public async Task<bool> ReadFrameAsync(Stream stream, CancellationToken token)
    {
        _written = 0;
        if (!await ReadExactAsync(stream, _buffer.AsMemory(0, PacketHeader.Size), token)) return false;
        var size = PacketHeader.ReadTotalSize(_buffer);
        if (size < PacketHeader.Size || size > PacketHeader.MaxFrameSize) throw new InvalidDataException("Link frame size is invalid.");
        if (!await ReadExactAsync(stream, _buffer.AsMemory(PacketHeader.Size, size - PacketHeader.Size), token))
            throw new IOException("Link closed mid-frame.");
        _written = size;
        return true;
    }

    private static async Task<bool> ReadExactAsync(Stream stream, Memory<byte> buffer, CancellationToken token)
    {
        var offset = 0;
        while (offset < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer[offset..], token);
            if (read == 0) return false;
            offset += read;
        }
        return true;
    }

    public void Advance(int count) => _written += count;
    public Memory<byte> GetMemory(int sizeHint = 0) { Grow(sizeHint); return _buffer.AsMemory(_written); }
    public Span<byte> GetSpan(int sizeHint = 0) { Grow(sizeHint); return _buffer.AsSpan(_written); }

    // 상한을 넘는 프레임은 여기서 막지 않는다. PacketHeader.Write 가 예전과 똑같이 거절한다.
    private void Grow(int sizeHint)
    {
        var required = _written + Math.Max(sizeHint, 1);
        if (required <= _buffer.Length) return;
        Array.Resize(ref _buffer, Math.Max(required, _buffer.Length * 2));
    }
}
