using System;
using System.Buffers;
using System.Buffers.Binary;

using SuperSocketLite.SocketEngine.Protocol;

using GatewayServer.Protocol;
using SharedProtocol;

namespace GatewayServer.Networking;

// 고정 크기 헤더를 먼저 읽어 바디 길이를 파악하는 수신 필터.
public sealed class PacketReceiveFilter : FixedHeaderReceiveFilter<NetworkPacket>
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

        // 헤더 크기보다 작은 TotalSize는 손상된 헤더다. 음수를 돌려주면 SuperSocketLite 의
        // ValidateBodyLength 가 필터를 오류 상태로 만들고 세션을 끊는다 — 프레이밍이 어긋난 채 계속 읽지 않는다.
        //
        // 상한이 봉인된 프레임 기준이다. 봉인은 안쪽 프레임에 헤더 6바이트와 인증 태그 16바이트를
        // 더하므로, 상한을 안쪽 기준으로 두면 가장 큰 시야 패킷이 봉인되는 순간 프레이밍이 무너진다.
        if (totalSize < PacketHeader.Size || totalSize > SecureFrame.MaxSize)
        {
            return -1;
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
