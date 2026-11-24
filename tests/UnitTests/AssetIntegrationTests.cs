using FieldServer.World;
using MemoryPack;
using Microsoft.Extensions.Time.Testing;
using SharedProtocol;
using SharedWorld;
using Xunit;

namespace UnitTests;

public class AssetIntegrationTests
{
    [Fact]
    public void 공격은_상태_버전을_올리고_시야_진입과_변화에_같은_순번을_싣는다()
    {
        var time = new FakeTimeProvider();
        var player = FieldFixtures.Player(time, level: 1);
        var version = player.SnapshotVersion;

        player.StartAttackCooldown(time.GetTimestamp());
        Assert.True(player.SnapshotVersion > version);

        var enter = new PlayerEnterData();
        player.FillEnter(enter, time.GetTimestamp());
        var delta = new PlayerDeltaData();
        player.FillDelta(delta, true, time.GetTimestamp());
        Assert.Equal(1, enter.AttackSequence);
        Assert.Equal(enter.AttackSequence, delta.State!.AttackSequence);

        player.FillDelta(delta, false, time.GetTimestamp());
        Assert.Null(delta.State);
    }

    [Fact]
    public void NPC의_거절된_반격과_사망_후_반격은_연출_순번을_늘리지_않는다()
    {
        var time = new FakeTimeProvider();
        var npc = new FieldNpc(new NpcSpawnData { NpcId = 1, NpcTypeId = 1 },
            new NpcTypeData { MaxHp = 30, Attack = 5, AttackCooldownMs = 1000 }, time);

        Assert.True(npc.TryBeginAttack(time.GetTimestamp()));
        Assert.False(npc.TryBeginAttack(time.GetTimestamp()));

        var enter = new NpcEnterData();
        npc.FillEnter(enter);
        var delta = new NpcDeltaData();
        npc.FillDelta(delta, true);
        Assert.Equal(1, enter.AttackSequence);
        Assert.Equal(enter.AttackSequence, delta.State!.AttackSequence);

        npc.TakeDamage(100, time.GetTimestamp());
        time.Advance(TimeSpan.FromSeconds(2));
        Assert.False(npc.TryBeginAttack(time.GetTimestamp()));
        Assert.Equal(1, npc.AttackSequence);
    }

    [Fact]
    public void 머리_모양을_포함한_외형은_패킷에서_유지된다()
    {
        var packet = MemoryPackSerializer.Serialize(new PlayerAppearance { HairStyle = 4, Hat = 8, Weapon = 11 });
        var received = MemoryPackSerializer.Deserialize<PlayerAppearance>(packet)!;

        Assert.Equal(4, received.HairStyle);
        Assert.Equal(8, received.Hat);
        Assert.Equal(11, received.Weapon);
    }

    [Theory]
    [InlineData('V', TileType.Cave, false)]
    [InlineData('A', TileType.Lava, true)]
    [InlineData('N', TileType.Snow, false)]
    [InlineData('M', TileType.Swamp, false)]
    public void 새_지형의_파일_기호와_통행_판정이_일치한다(char symbol, TileType tile, bool blocked)
    {
        Assert.Equal(tile, MapDataFile.Legend[symbol]);
        Assert.Equal(blocked, tile.BlocksMovement());

        var map = new MapDataFile { MapId = 20, Name = "검사", Tiles = [new string(symbol, 3)], SpawnX = 32, SpawnY = 32 }.ToDefinition();
        Assert.Equal(!blocked, map.IsTileWalkable(0, 0));
        Assert.Equal(new string(symbol, 3), MapDataFile.From(map).Tiles[0]);
    }

    [Fact]
    public void 모든_오브젝트의_충돌_사각형이_풋프린트_안에_있다()
    {
        foreach (var type in Enum.GetValues<MapObjectType>())
        {
            var shape = MapObjectCatalog.Of(type);
            Assert.InRange(shape.CollisionX + shape.CollisionWidth, 0, shape.Width);
            Assert.InRange(shape.CollisionY + shape.CollisionHeight, 0, shape.Height);
        }

        Assert.Equal(new MapObjectDefinition(4, 5, 0, 2, 4, 3), MapObjectCatalog.Of(MapObjectType.Church));
        Assert.Equal(10, (int)TileType.Cave); // 기존 저장된 enum 번호는 바꾸지 않는다.
        Assert.Equal(16, (int)MapObjectType.Inn);
    }
}
