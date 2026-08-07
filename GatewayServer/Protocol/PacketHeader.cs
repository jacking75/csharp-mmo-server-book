using System;
using System.Buffers.Binary;

namespace GatewayServer.Protocol;

// 전송 패킷의 6바이트 헤더를 읽고 쓴다.
// 레이아웃: [0] MemoryPack이 붙이는 선두 바이트 | [1..2] TotalSize(UInt16 LE) | [3..4] Id(UInt16 LE) | [5] Type
// 메시지를 MemoryPack으로 직렬화한 뒤 이 위치들에 실제 값을 덮어써서 헤더를 완성한다.
public static class PacketHeader
{
    public const int MemoryPackStartPos = 1;
    public const int Size = 6;

    public static PacketId ReadId(byte[] packet)
        => (PacketId)BinaryPrimitives.ReadUInt16LittleEndian(packet.AsSpan(MemoryPackStartPos + 2));

    public static void Write(byte[] packet, PacketId id, byte type = 0)
    {
        var span = packet.AsSpan(MemoryPackStartPos);
        BinaryPrimitives.WriteUInt16LittleEndian(span, (ushort)packet.Length);
        BinaryPrimitives.WriteUInt16LittleEndian(span.Slice(2), (ushort)id);
        span[4] = type;
    }

    public static void WriteId(byte[] packet, PacketId id)
        => BinaryPrimitives.WriteUInt16LittleEndian(packet.AsSpan(MemoryPackStartPos + 2), (ushort)id);
}
