using System.Buffers.Binary;
using MemoryPack;
using SharedProtocol;
using Xunit;

namespace UnitTests;

/// <summary>모든 패킷 앞 6바이트는 길이·ID·타입이다. 왕복과 프레임 크기 경계만 확인한다.</summary>
public class PacketHeaderTests
{
    [Fact]
    public void Write_뒤에_ReadId가_같은_ID를_돌려준다()
    {
        var packet = MemoryPackSerializer.Serialize(new UseSkillRequest { SkillId = 1001, TargetNpcId = 7 });

        PacketHeader.Write(packet, PacketId.UseSkillRequest);

        Assert.Equal((ushort)PacketId.UseSkillRequest, PacketHeader.ReadId(packet));
        Assert.Equal(packet.Length, BinaryPrimitives.ReadUInt16LittleEndian(packet.AsSpan(PacketHeader.MemoryPackStartPos)));

        var restored = MemoryPackSerializer.Deserialize<UseSkillRequest>(packet);
        Assert.Equal(1001, restored?.SkillId);
        Assert.Equal(7, restored?.TargetNpcId);
    }

    [Fact]
    public void WriteId_는_이미_쓴_ID를_덮어쓴다()
    {
        var packet = MemoryPackSerializer.Serialize(new MoveInput { Sequence = 1 });
        PacketHeader.Write(packet, PacketId.MoveInput);

        PacketHeader.WriteId(packet, 4321);

        Assert.Equal(4321, PacketHeader.ReadId(packet));
    }

    [Fact]
    public void Write_헤더보다_작은_프레임을_거절한다()
        => Assert.Throws<ArgumentOutOfRangeException>(
            () => PacketHeader.Write(new byte[PacketHeader.Size - 1], PacketId.LoginRequest));

    [Fact]
    public void Write_최대_프레임을_넘는_패킷을_거절한다()
    {
        PacketHeader.Write(new byte[PacketHeader.MaxFrameSize], PacketId.LoginRequest);

        Assert.Throws<ArgumentOutOfRangeException>(
            () => PacketHeader.Write(new byte[PacketHeader.MaxFrameSize + 1], PacketId.LoginRequest));
    }
}
