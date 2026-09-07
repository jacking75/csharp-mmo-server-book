using System;
using System.Buffers;
using System.Buffers.Binary;

using SuperSocketLite.SocketBase.Protocol;
using SuperSocketLite.SocketEngine.Protocol;

using GatewayServer.Protocol;
using SharedProtocol;

namespace GatewayServer.Networking;

// 고정 크기 헤더를 먼저 읽어 바디 길이를 파악하는 수신 필터.
public sealed class PacketReceiveFilter : FixedHeaderSequenceReceiveFilter<NetworkPacket>
{
    public PacketReceiveFilter()
        : base(PacketHeader.Size)
    {
    }

    protected override int GetBodyLengthFromHeader(ReadOnlySequence<byte> header)
    {
        Span<byte> buffer = stackalloc byte[PacketHeader.Size];
        header.CopyTo(buffer);

        var totalSize = BinaryPrimitives.ReadUInt16LittleEndian(
            buffer.Slice(PacketHeader.MemoryPackStartPos, 2));

        // 헤더 크기보다 작은 TotalSize는 손상된 헤더다. 음수 바디 길이로 프레이밍이 무너지지 않도록
        // 필터를 오류 상태로 만들어 SuperSocketLite가 세션을 끊게 한다.
        if (totalSize < PacketHeader.Size || totalSize > PacketHeader.MaxFrameSize)
        {
            State = FilterState.Error;
            return 0;
        }

        return totalSize - PacketHeader.Size;
    }

    protected override NetworkPacket ResolveRequestInfo(ReadOnlySequence<byte> header, ReadOnlySequence<byte> body)
    {
        var data = new byte[header.Length + body.Length];

        header.CopyTo(data);
        if (!body.IsEmpty)
        {
            body.CopyTo(data.AsSpan((int)header.Length));
        }

        return new NetworkPacket(data);
    }
}
