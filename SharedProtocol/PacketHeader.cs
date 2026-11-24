using System;
using System.Buffers.Binary;

namespace SharedProtocol;

public static class PacketHeader
{
    public const int MemoryPackStartPos = 1;
    public const int Size = 6;
    public const int MaxFrameSize = 8192;

    /// <summary>
    /// 이 빌드가 말하는 프로토콜 버전이다. 헤더의 6번째 바이트에 실린다.
    /// 전에는 늘 0이고 아무도 읽지 않는 죽은 필드였다. 패킷 배치가 바뀌면 이 값을 올린다.
    /// </summary>
    public const byte ProtocolVersion = 4;

    private const int VersionOffset = MemoryPackStartPos + 4;

    public static ushort ReadId(byte[] packet)
        => BinaryPrimitives.ReadUInt16LittleEndian(packet.AsSpan(MemoryPackStartPos + 2));

    /// <summary>풀에서 빌리거나 되쓰는 버퍼를 그대로 읽는다. 프레임마다 배열을 새로 만들지 않기 위한 것이다.</summary>
    public static ushort ReadId(ReadOnlySpan<byte> packet)
        => BinaryPrimitives.ReadUInt16LittleEndian(packet[(MemoryPackStartPos + 2)..]);

    /// <summary>프레임에 적힌 전체 길이. 헤더만 읽은 상태에서 남은 바디 길이를 계산할 때 쓴다.</summary>
    public static ushort ReadTotalSize(ReadOnlySpan<byte> header)
        => BinaryPrimitives.ReadUInt16LittleEndian(header[MemoryPackStartPos..]);

    /// <summary>보낸 쪽이 새긴 프로토콜 버전. 로그인 때 이 값으로 버전을 협상한다.</summary>
    public static byte ReadVersion(byte[] packet)
    {
        EnsureHeader(packet);
        return packet[VersionOffset];
    }

    public static void Write(byte[] packet, PacketId id, byte version = ProtocolVersion)
    {
        EnsureFrameSize(packet);

        var span = packet.AsSpan(MemoryPackStartPos);
        BinaryPrimitives.WriteUInt16LittleEndian(span, (ushort)packet.Length);
        BinaryPrimitives.WriteUInt16LittleEndian(span.Slice(2), (ushort)id);
        span[4] = version;
    }

    /// <summary>이미 직렬화된 버퍼의 앞부분에 헤더만 새긴다. 버퍼 풀에서 빌린 조각에 쓴다.</summary>
    public static void Write(Span<byte> packet, PacketId id, byte version = ProtocolVersion)
    {
        if (packet.Length is < Size or > MaxFrameSize)
        {
            throw new ArgumentOutOfRangeException(nameof(packet), "Packet size must be between the header size and 8192 bytes.");
        }

        var span = packet[MemoryPackStartPos..];
        BinaryPrimitives.WriteUInt16LittleEndian(span, (ushort)packet.Length);
        BinaryPrimitives.WriteUInt16LittleEndian(span.Slice(2), (ushort)id);
        span[4] = version;
    }

    public static void WriteId(byte[] packet, ushort id)
    {
        EnsureHeader(packet);
        BinaryPrimitives.WriteUInt16LittleEndian(packet.AsSpan(MemoryPackStartPos + 2), id);
    }

    public static void WriteId(Span<byte> packet, ushort id)
    {
        if (packet.Length < Size)
        {
            throw new ArgumentOutOfRangeException(nameof(packet), "Packet is smaller than the protocol header.");
        }

        BinaryPrimitives.WriteUInt16LittleEndian(packet[(MemoryPackStartPos + 2)..], id);
    }

    private static void EnsureFrameSize(byte[] packet)
    {
        EnsureHeader(packet);

        if (packet.Length > MaxFrameSize || packet.Length > ushort.MaxValue)
        {
            throw new ArgumentOutOfRangeException(nameof(packet), "Packet size must be between the header size and 8192 bytes.");
        }
    }

    private static void EnsureHeader(byte[] packet)
    {
        ArgumentNullException.ThrowIfNull(packet);

        if (packet.Length < Size)
        {
            throw new ArgumentOutOfRangeException(nameof(packet), "Packet is smaller than the protocol header.");
        }
    }
}
