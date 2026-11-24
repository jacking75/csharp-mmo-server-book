using FieldServer.World;
using MemoryPack;
using SharedProtocol;
using Xunit;

namespace UnitTests;

public class NpcVisualProtocolTests
{
    [Fact]
    public void 재사용한_시야_항목에도_스폰의_몬스터_종류가_실린다()
    {
        var entry = new NpcEnterData { NpcTypeId = 99 };
        var npc = new FieldNpc(new NpcSpawnData { NpcId = 42, NpcTypeId = 2, PositionX = 100, PositionY = 200 },
            new NpcTypeData { NpcTypeId = 2, MaxHp = 45 }, TimeProvider.System);

        npc.FillEnter(entry);
        var packet = MemoryPackSerializer.Serialize(new EntityEnter { Npcs = [entry] });
        var decoded = MemoryPackSerializer.Deserialize<EntityEnter>(packet)!;

        var received = Assert.Single(decoded.Npcs);
        Assert.Equal(2, received.NpcTypeId);
        Assert.Equal(42, received.NpcId);
        Assert.Equal(45, received.Hp);
    }

    [Fact]
    public void 일반_MemoryPack_객체의_필드_추가는_구버전_수신자와_호환되지_않는다()
    {
        var packet = MemoryPackSerializer.Serialize(new NpcEnterData { NpcId = 3, NpcTypeId = 2, Hp = 45, MaxHp = 45 });

        Assert.Throws<MemoryPackSerializationException>(() => MemoryPackSerializer.Deserialize<LegacyNpcEnterData>(packet));
        Assert.Equal(4, PacketHeader.ProtocolVersion);
    }
}

[MemoryPackable]
public partial class LegacyNpcEnterData
{
    [MemoryPackOrder(0)] public long NpcId { get; set; }
    [MemoryPackOrder(1)] public ushort X { get; set; }
    [MemoryPackOrder(2)] public ushort Y { get; set; }
    [MemoryPackOrder(3)] public byte Facing { get; set; }
    [MemoryPackOrder(4)] public int Hp { get; set; }
    [MemoryPackOrder(5)] public int MaxHp { get; set; }
}
