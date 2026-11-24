using FieldServer.World;
using Microsoft.Extensions.Time.Testing;
using SharedProtocol;
using Xunit;

namespace UnitTests;

/// <summary>
/// 전투 수치는 코드 상수가 아니라 표에서 온다. 능력치 합산과 피해 공식이 서버에서만 계산되는지 본다.
/// </summary>
public class CombatStatTests
{
    private static EquipmentStateData Equipment(params (long ItemId, int Attack, int Defence)[] equipped) => new()
    {
        CharacterId = 1,
        Items = [.. equipped.Select(item => new EquipmentItemData
        {
            CharacterItemId = item.ItemId, Slot = 4, Attack = item.Attack, Defence = item.Defence, Quantity = 1, MaxStack = 1,
        })],
        Equipped = [.. equipped.Select(item => new EquipmentSlotData { Slot = 4, CharacterItemId = item.ItemId })],
        Appearance = new PlayerAppearance { ClassCode = (byte)CharacterClassCode.Warrior },
    };

    private static PlayerState PlayerWith(EquipmentStateData equipment, FakeTimeProvider? time = null)
    {
        var runtime = FieldFixtures.Runtime(level: 1);
        runtime.Equipment = equipment;
        return new PlayerState(FieldFixtures.Admission(), runtime, FieldFixtures.Stats(), time ?? new FakeTimeProvider());
    }

    [Fact]
    public void 기본_능력치는_표의_직업_레벨_행에서_온다()
    {
        var player = FieldFixtures.Player(new FakeTimeProvider(), level: 1);

        Assert.Equal(100, player.MaxHp);
        Assert.Equal(10, player.Attack);
        Assert.Equal(5, player.Defence);
        Assert.Equal(240f, player.MoveSpeed);
        Assert.Equal(80f, player.AttackRange);
    }

    [Fact]
    public void 표에_없는_레벨은_가장_가까운_낮은_레벨_행을_쓴다()
    {
        // 표에는 1~3레벨만 있다. 9레벨은 3레벨 값으로 떨어진다.
        var player = FieldFixtures.Player(new FakeTimeProvider(), level: 9);

        Assert.Equal(140, player.MaxHp);
        Assert.Equal(16, player.Attack);
    }

    [Fact]
    public void 표를_읽지_못하면_내장_기본값으로_동작한다()
    {
        var player = new PlayerState(
            FieldFixtures.Admission(), FieldFixtures.Runtime(), new StatCatalog(), new FakeTimeProvider());

        Assert.Equal(StatCatalog.Fallback.MaxHp, player.MaxHp);
        Assert.Equal(StatCatalog.Fallback.Attack, player.Attack);
    }

    [Fact]
    public void 장착한_장비의_공격_방어가_기본값에_더해진다()
    {
        var player = PlayerWith(Equipment((10, 5, 0), (11, 0, 4)));

        Assert.Equal(15, player.Attack);
        Assert.Equal(9, player.Defence);
    }

    [Fact]
    public void 인벤토리에만_있고_장착하지_않은_장비는_능력치에_들어가지_않는다()
    {
        var state = Equipment((10, 5, 0));
        var unequipped = new EquipmentItemData { CharacterItemId = 99, Slot = 4, Attack = 100, Defence = 100, Quantity = 1, MaxStack = 1 };
        state.Items = [.. state.Items, unequipped];

        var player = PlayerWith(state);

        Assert.Equal(15, player.Attack);
    }

    [Fact]
    public void 장비를_바꾸면_능력치가_다시_계산된다()
    {
        var player = PlayerWith(Equipment((10, 5, 0)));
        Assert.Equal(15, player.Attack);

        player.ResetConfirmedInventory(Equipment((11, 1, 0)), new EconomyRules(FieldFixtures.Stats(), new SkillCatalog(), new ItemCatalog()));
        Assert.Equal(11, player.Attack);
    }

    [Fact]
    public void 공격력_버프는_장비를_더한_뒤의_공격력에_백분율로_붙는다()
    {
        var time = new FakeTimeProvider();
        var player = PlayerWith(Equipment((10, 10, 0)), time);  // 기본 10 + 장비 10 = 20

        player.ApplyBuff(FieldFixtures.Buff(2, SkillBuffKind.AttackPower, value: 50, durationMs: 10000), time.GetTimestamp());

        Assert.Equal(30, player.Attack);
    }

    [Theory]
    [InlineData(10, 2, 8)]
    [InlineData(10, 10, 1)]   // 방어가 공격과 같아도 최소 1은 들어간다
    [InlineData(3, 100, 1)]   // 방어가 훨씬 높아도 마찬가지다
    public void 피해는_공격에서_방어를_뺀_값이고_최소_1이다(int attack, int defence, int expected)
        => Assert.Equal(expected, CombatFormula.Damage(attack, defence));

    [Theory]
    [InlineData(40, 50, 20)]
    [InlineData(40, 100, 1)]
    [InlineData(40, 0, 40)]
    public void 백분율_감소는_적용_후에도_최소_1을_남긴다(int damage, int percent, int expected)
        => Assert.Equal(expected, CombatFormula.Reduce(damage, percent));
}
