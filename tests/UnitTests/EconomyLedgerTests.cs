using FieldServer.World;
using Microsoft.Extensions.Time.Testing;
using SharedProtocol;
using Xunit;

namespace UnitTests;

/// <summary>
/// 처치 보상·장비·버리기·상점은 DB 응답 전에 메모리에 먼저 반영하고, DB가 거절하면 되돌린다.
/// 되돌릴 때 그 사이에 들어온 다른 변경이 지워지거나, 앞 변경에 기대던 뒤 변경이 그대로 남으면 메모리와 DB가 갈라진다.
/// </summary>
public class EconomyLedgerTests
{
    private const int Potion = 3001;
    private const int Sword = 4001;

    private static EconomyRules Rules()
    {
        var items = new ItemCatalog();
        items.Load(new ItemCatalogData
        {
            InventoryCapacity = 3,
            Items =
            [
                new ItemMasterData { Code = Potion, Name = "물약", Slot = EquipmentItemData.NoSlot, MaxStack = 2, Price = 100, Tradable = true },
                new ItemMasterData { Code = Sword, Name = "검", Slot = (byte)EquipmentSlotCode.Weapon, MaxStack = 1, LimitLevel = 2, Attack = 5 },
            ],
        });

        var skills = new SkillCatalog();
        skills.Load([new SkillData { SkillId = 77, Name = "2레벨 스킬", ClassCode = SkillData.AllClasses, RequiredLevel = 2 }]);
        return new EconomyRules(FieldFixtures.Stats(), skills, items);
    }

    private static PlayerState Player(long gold = 0, int level = 1, params EquipmentItemData[] items)
    {
        var runtime = FieldFixtures.Runtime(level: level);
        runtime.Gold = gold;
        runtime.LearnedSkillIds = [];
        runtime.Equipment = new EquipmentStateData
        {
            CharacterId = 1,
            Gold = gold,
            Items = items,
            Equipped = [new EquipmentSlotData { Slot = (byte)EquipmentSlotCode.Weapon }],
        };
        return new PlayerState(FieldFixtures.Admission(), runtime, FieldFixtures.Stats(), new FakeTimeProvider());
    }

    private static EquipmentItemData Item(long itemId, int code, int quantity = 1, int maxStack = 1, byte slot = EquipmentItemData.NoSlot,
        int limitLevel = 0) => new()
    {
        CharacterItemId = itemId, Code = code, Quantity = quantity, MaxStack = maxStack, Slot = slot, LimitLevel = limitLevel,
    };

    [Fact]
    public void 거절된_변경만_빠지고_그_사이에_들어온_변경은_남는다()
    {
        var rules = Rules();
        var player = Player(gold: 1000);

        Assert.True(player.TryBeginEconomy("buy", new ShopPurchase(Potion, 2, [101]), rules));
        Assert.True(player.TryBeginEconomy("kill", new KillReward(exp: 10, gold: 50, items: []), rules));
        Assert.Equal(850, player.Gold);   // 1000 - 물약 2개(200) + 처치 50

        Assert.Empty(player.RevertEconomy("buy", rules));

        // 구매 전 골드(1000)로 덮어쓰면 처치 보상 50이 사라진다. 구매만 빠져야 한다.
        Assert.Equal(1050, player.Gold);
        Assert.Equal(10, player.Exp);
        Assert.Empty(player.Equipment.Items);
    }

    [Fact]
    public void 앞_변경이_거절되면_그것에_기대던_뒤_변경은_성립하지_않는다고_알려_준다()
    {
        var rules = Rules();
        var player = Player(gold: 0);

        // 처치 보상의 골드로 물약을 산다. 처치 보상이 거절되면 이 구매는 살 돈이 없던 것이 된다.
        Assert.True(player.TryBeginEconomy("kill", new KillReward(exp: 0, gold: 200, items: []), rules));
        Assert.True(player.TryBeginEconomy("buy", new ShopPurchase(Potion, 2, [101]), rules));

        Assert.Equal(["buy"], player.RevertEconomy("kill", rules));
        Assert.Equal(0, player.Gold);
        Assert.Empty(player.Equipment.Items);
    }

    [Fact]
    public void 확정된_변경은_되돌릴_변경이_거절돼도_남는다()
    {
        var rules = Rules();
        var player = Player(gold: 0);

        Assert.True(player.TryBeginEconomy("first", new KillReward(exp: 0, gold: 30, items: []), rules));
        Assert.True(player.TryBeginEconomy("second", new KillReward(exp: 0, gold: 20, items: []), rules));

        Assert.True(player.ConfirmEconomy("first", rules, out var invalid));
        Assert.Empty(invalid);
        player.RevertEconomy("second", rules);

        Assert.Equal(30, player.Gold);
        Assert.False(player.HasPendingEconomy);
    }

    [Fact]
    public void 드롭은_정해진_칸에_쌓이고_새_칸은_정해진_번호로_생긴다()
    {
        var rules = Rules();
        var player = Player(items: Item(7, Potion, quantity: 1, maxStack: 2));

        var reward = new KillReward(exp: 0, gold: 0, items:
        [
            new ItemGrantData { ItemCode = Potion, StackOnItemId = 7 },
            new ItemGrantData { ItemCode = Potion, NewItemId = 500 },
        ]);
        Assert.True(player.TryBeginEconomy("kill", reward, rules));

        Assert.Equal(2, player.Equipment.Items.Single(item => item.CharacterItemId == 7).Quantity);
        Assert.Equal(1, player.Equipment.Items.Single(item => item.CharacterItemId == 500).Quantity);
    }

    [Fact]
    public void 가득_찬_칸에_쌓으라는_드롭은_성립하지_않는다()
    {
        var rules = Rules();
        var player = Player(items: Item(7, Potion, quantity: 2, maxStack: 2));

        var reward = new KillReward(exp: 0, gold: 0, items: [new ItemGrantData { ItemCode = Potion, StackOnItemId = 7 }]);

        Assert.False(player.TryBeginEconomy("kill", reward, rules));
        Assert.Equal(2, player.Equipment.Items.Single().Quantity);
    }

    [Fact]
    public void 레벨업하면_스킬을_배우고_HP가_차며_되돌리면_레벨과_스킬도_돌아간다()
    {
        var rules = Rules();
        var player = Player(level: 1);
        player.ApplyDamage(50, nowUnixMs: 1000, out _);

        Assert.True(player.TryBeginEconomy("kill", new KillReward(exp: 110, gold: 0, items: []), rules));
        Assert.Equal(2, player.Level);
        Assert.Equal(10, player.Exp);
        Assert.Equal(120, player.Hp);
        Assert.True(player.HasLearned(77));

        player.RevertEconomy("kill", rules);

        Assert.Equal(1, player.Level);
        Assert.Equal(0, player.Exp);
        Assert.False(player.HasLearned(77));
        Assert.Equal(100, player.Hp);
    }

    [Fact]
    public void 죽은_채로_레벨업해도_되살아나지_않는다()
    {
        var rules = Rules();
        var player = Player(level: 1);
        player.ApplyDamage(1000, nowUnixMs: 1000, out _);

        Assert.True(player.TryBeginEconomy("kill", new KillReward(exp: 110, gold: 0, items: []), rules));

        Assert.True(player.Dead);
        Assert.Equal(0, player.Hp);
    }

    [Fact]
    public void 레벨_제한에_걸리는_장비는_장착되지_않고_레벨이_오르면_장착된다()
    {
        var rules = Rules();
        var player = Player(level: 1, items: Item(9, Sword, slot: (byte)EquipmentSlotCode.Weapon, limitLevel: 2));

        Assert.False(player.TryBeginEconomy("equip", new EquipmentSwap((byte)EquipmentSlotCode.Weapon, 9, expectedVersion: 0), rules));

        Assert.True(player.TryBeginEconomy("kill", new KillReward(exp: 100, gold: 0, items: []), rules));
        Assert.True(player.TryBeginEconomy("equip", new EquipmentSwap((byte)EquipmentSlotCode.Weapon, 9, expectedVersion: 0), rules));

        var weapon = player.Equipment.Equipped.Single();
        Assert.Equal(9, weapon.CharacterItemId);
        Assert.Equal(1, weapon.Version);

        // 레벨을 올려 준 처치가 거절되면 그 레벨에 기대던 장착도 성립하지 않는다.
        Assert.Equal(["equip"], player.RevertEconomy("kill", rules));
    }

    [Fact]
    public void 장착_중인_아이템은_버리거나_팔_수_없다()
    {
        var rules = Rules();
        var player = Player(level: 2, items: Item(9, Sword, slot: (byte)EquipmentSlotCode.Weapon, limitLevel: 2));
        Assert.True(player.TryBeginEconomy("equip", new EquipmentSwap((byte)EquipmentSlotCode.Weapon, 9, expectedVersion: 0), rules));

        Assert.False(player.TryBeginEconomy("discard", new ItemDiscard(9), rules));
        Assert.False(player.TryBeginEconomy("sell", new ShopSale(9), rules));
    }

    [Fact]
    public void 가방이_모자라면_구매가_성립하지_않는다()
    {
        var rules = Rules();
        var player = Player(gold: 10_000, items: [Item(1, Sword), Item(2, Sword)]);

        // 칸 3개 중 2개가 찼다. 물약 3개는 스택 2라 두 칸이 필요하다.
        Assert.False(player.TryBeginEconomy("buy", new ShopPurchase(Potion, 3, [101, 102]), rules));
        Assert.True(player.TryBeginEconomy("buy", new ShopPurchase(Potion, 2, [101]), rules));
    }

    [Fact]
    public void 판매가는_그_칸의_수량_전체로_계산한다()
    {
        var rules = Rules();
        var player = Player(gold: 0, items: Item(7, Potion, quantity: 2, maxStack: 2));

        Assert.True(player.TryBeginEconomy("sell", new ShopSale(7), rules));

        Assert.Equal(100, player.Gold);   // 100 * 2개 * 50%
        Assert.Empty(player.Equipment.Items);
    }
}
