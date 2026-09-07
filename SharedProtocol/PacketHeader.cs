using System;
using System.Buffers.Binary;

namespace SharedProtocol;

public static class PacketHeader
{
    public const int MemoryPackStartPos = 1;
    public const int Size = 6;
    public const int MaxFrameSize = 8192;

    public static ushort ReadId(byte[] packet)
        => BinaryPrimitives.ReadUInt16LittleEndian(packet.AsSpan(MemoryPackStartPos + 2));

    public static void Write(byte[] packet, PacketId id, byte type = 0)
    {
        EnsureFrameSize(packet);

        var span = packet.AsSpan(MemoryPackStartPos);
        BinaryPrimitives.WriteUInt16LittleEndian(span, (ushort)packet.Length);
        BinaryPrimitives.WriteUInt16LittleEndian(span.Slice(2), (ushort)id);
        span[4] = type;
    }

    public static void WriteId(byte[] packet, ushort id)
    {
        EnsureHeader(packet);
        BinaryPrimitives.WriteUInt16LittleEndian(packet.AsSpan(MemoryPackStartPos + 2), id);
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
