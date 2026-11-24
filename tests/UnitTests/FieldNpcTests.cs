using FieldServer.World;
using Microsoft.Extensions.Time.Testing;
using SharedProtocol;
using Xunit;

namespace UnitTests;

/// <summary>
/// 활성 맵의 NPC는 Field가 직접 소유한다. HP·사망·리스폰·반격 쿨다운이 Field 틱 안에서 끝나는지 본다.
/// </summary>
public class FieldNpcTests
{
    private static NpcSpawnData Spawn() => new()
    {
        NpcId = 101, MapId = 1, NpcTypeId = 1,
        SpawnX = 320, SpawnY = 640, PatrolX = 384, PatrolY = 640, MoveSpeed = 64,
        PositionX = 320, PositionY = 640,
    };

    private static (FieldNpc Npc, FakeTimeProvider Time) Npc()
    {
        var time = new FakeTimeProvider();
        var types = FieldFixtures.NpcTypes();

        return (new FieldNpc(Spawn(), types.For(1), time), time);
    }

    [Fact]
    public void 최대_HP와_보상은_NpcType_표에서_온다()
    {
        var (npc, _) = Npc();

        Assert.Equal(30, npc.Hp);
        Assert.Equal(30, npc.Type.MaxHp);
        Assert.Equal(25, npc.Type.ExpReward);
        Assert.Equal(5, npc.Type.Attack);
    }

    [Fact]
    public void 죽으면_남은_HP까지만_깎이고_처치_순번이_오른다()
    {
        var (npc, time) = Npc();

        Assert.Equal(10, npc.TakeDamage(10, time.GetTimestamp()));
        Assert.Equal(20, npc.TakeDamage(1000, time.GetTimestamp()));
        Assert.False(npc.Alive);
        Assert.Equal(1, npc.DeathSequence);

        // 이미 죽은 NPC를 다시 때려도 처치가 두 번으로 세어지지 않는다.
        Assert.Equal(0, npc.TakeDamage(10, time.GetTimestamp()));
        Assert.Equal(1, npc.DeathSequence);
    }

    [Fact]
    public void 리스폰은_표의_RespawnMs가_지나야_일어난다()
    {
        var (npc, time) = Npc();
        npc.TakeDamage(1000, time.GetTimestamp());

        time.Advance(TimeSpan.FromMilliseconds(4999));
        npc.Tick(time.GetTimestamp());
        Assert.False(npc.Alive);

        time.Advance(TimeSpan.FromMilliseconds(1));
        npc.Tick(time.GetTimestamp());
        Assert.True(npc.Alive);
        Assert.Equal(30, npc.Hp);
        Assert.Equal(320f, npc.X);
    }

    [Fact]
    public void 반격은_쿨다운_동안_한_번만_나간다()
    {
        var (npc, time) = Npc();

        Assert.True(npc.TryBeginAttack(time.GetTimestamp()));

        time.Advance(TimeSpan.FromMilliseconds(999));
        Assert.False(npc.TryBeginAttack(time.GetTimestamp()));

        time.Advance(TimeSpan.FromMilliseconds(1));
        Assert.True(npc.TryBeginAttack(time.GetTimestamp()));
    }

    [Fact]
    public void 죽은_NPC는_시야에서_빠지고_리스폰하면_다시_들어온다()
    {
        var time = new FakeTimeProvider();
        var world = new FieldWorld(FieldFixtures.Stats(), FieldFixtures.NpcTypes(), time);
        world.LoadNpcs([Spawn()]);

        Assert.Single(world.LiveNpcsOn(1));
        Assert.True(world.TryGetNpc(101, out var npc));

        npc.TakeDamage(1000, time.GetTimestamp());
        world.Tick(time.GetTimestamp());
        Assert.Empty(world.LiveNpcsOn(1));

        time.Advance(TimeSpan.FromMilliseconds(5000));
        world.Tick(time.GetTimestamp());
        Assert.Single(world.LiveNpcsOn(1));
    }

    [Fact]
    public void 기본_공격에도_쿨다운이_있어_무제한_연타가_막힌다()
    {
        var time = new FakeTimeProvider();
        var player = FieldFixtures.Player(time, level: 1);

        Assert.True(player.AttackReady(time.GetTimestamp()));
        player.StartAttackCooldown(time.GetTimestamp());
        Assert.False(player.AttackReady(time.GetTimestamp()));

        time.Advance(TimeSpan.FromMilliseconds(599));
        Assert.False(player.AttackReady(time.GetTimestamp()));

        time.Advance(TimeSpan.FromMilliseconds(1));
        Assert.True(player.AttackReady(time.GetTimestamp()));
    }

    [Fact]
    public void 드롭_확률이_1000이면_반드시_나오고_0인_표는_비어_있다()
    {
        var catalog = FieldFixtures.NpcTypes();

        Assert.Equal([3001], catalog.RollDrops(1, new Random(1)));
        Assert.Empty(catalog.RollDrops(999, new Random(1)));
    }

    [Fact]
    public void 드롭이_보상_요청_상한보다_많이_나오면_상한만큼만_남겨_보상이_거절되지_않게_한다()
    {
        var catalog = new NpcTypeCatalog();
        var drops = Enumerable.Range(1, 20).Select(code => new DropEntryData { NpcTypeId = 4, ItemCode = 3000 + code, Permille = 1000 });
        catalog.Load([], drops);

        var rolled = catalog.RollDrops(4, new Random(1));

        Assert.Equal(CombatRewardRequest.MaxItemCodes, rolled.Length);
        Assert.Equal(rolled.Length, rolled.Distinct().Count());
    }

    [Fact]
    public void 알_수_없는_NpcTypeId는_내장_기본값으로_떨어진다()
    {
        var type = FieldFixtures.NpcTypes().For(999);

        Assert.Equal(NpcTypeCatalog.Fallback.MaxHp, type.MaxHp);
    }
}
