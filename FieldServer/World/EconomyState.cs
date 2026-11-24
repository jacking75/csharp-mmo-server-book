using SharedProtocol;
using SharedWorld;

namespace FieldServer.World;

/// <summary>
/// 캐릭터의 재화·성장·가방 — 골드, 레벨·경험치, 배운 스킬, 아이템, 장착 칸.
///
/// <see cref="PlayerState"/>는 이것을 두 벌 든다. DB가 확인한 것, 그리고 그 위에 아직 DB 결과를 모르는 변경을 순서대로 얹은
/// "보이는 것"이다. 변경은 언제나 사본(<see cref="Clone"/>)에 적용하므로, 적용 도중에 성립하지 않아 그만두어도 원래 상태는 그대로다.
/// </summary>
public sealed class EconomyState
{
    public long Gold { get; set; }
    public int Level { get; set; }
    public long Exp { get; set; }
    public HashSet<int> LearnedSkills { get; private init; } = [];
    public List<EquipmentItemData> Items { get; private init; } = [];
    public EquipmentSlotData[] Equipped { get; private set; } = [];
    public PlayerAppearance Appearance { get; private set; } = new();

    public static EconomyState From(int level, long exp, IEnumerable<int> learnedSkills, EquipmentStateData equipment)
    {
        var state = new EconomyState { Level = level, Exp = exp, LearnedSkills = [.. learnedSkills] };
        state.SetInventory(equipment);
        return state;
    }

    public EconomyState Clone() => new()
    {
        Gold = Gold,
        Level = Level,
        Exp = Exp,
        LearnedSkills = [.. LearnedSkills],
        Items = [.. Items.Select(Copy)],
        Equipped = [.. Equipped.Select(slot => new EquipmentSlotData { Slot = slot.Slot, CharacterItemId = slot.CharacterItemId, Version = slot.Version })],
        Appearance = Copy(Appearance),
    };

    /// <summary>DB에서 읽은 가방·장착·외형·골드로 바꾼다. 레벨·경험치·스킬은 그대로다.</summary>
    public void SetInventory(EquipmentStateData equipment)
    {
        Gold = equipment.Gold;
        Items.Clear();
        Items.AddRange(equipment.Items.Select(Copy));
        Equipped = [.. equipment.Equipped.Select(slot => new EquipmentSlotData { Slot = slot.Slot, CharacterItemId = slot.CharacterItemId, Version = slot.Version })];
        Appearance = Copy(equipment.Appearance);
    }

    /// <summary>골드, 칸마다의 번호·코드·수량, 장착 칸마다의 번호·버전이 같은가. 아이템 정의에서 오는 값은 보지 않는다.</summary>
    public bool InventoryMatches(EquipmentStateData other)
        => Gold == other.Gold
            && Items.Select(item => (item.CharacterItemId, item.Code, item.Quantity)).OrderBy(item => item.CharacterItemId)
                .SequenceEqual(other.Items.Select(item => (item.CharacterItemId, item.Code, item.Quantity)).OrderBy(item => item.CharacterItemId))
            && Equipped.Select(slot => (slot.Slot, slot.CharacterItemId, slot.Version)).OrderBy(slot => slot.Slot)
                .SequenceEqual(other.Equipped.Select(slot => (slot.Slot, slot.CharacterItemId, slot.Version)).OrderBy(slot => slot.Slot));

    public EquipmentItemData? Item(long itemId) => Items.Find(item => item.CharacterItemId == itemId);

    public bool IsEquipped(long itemId) => itemId != 0 && Equipped.Any(slot => slot.CharacterItemId == itemId);

    /// <summary>경험치를 더하고, 넘긴 레벨만큼 올리고, 그 사이에 조건을 채운 스킬을 배운다.</summary>
    public void GainExp(long exp, EconomyRules rules)
    {
        var startLevel = Level;
        (Level, Exp) = Progression.LevelUp(rules.NeedExp, Level, Exp + exp);
        LearnedSkills.UnionWith(Progression.UnlockedSkills(rules.ClassSkills(Appearance.ClassCode), startLevel, Level));
    }

    /// <summary>장착 칸이 바뀌면 외형도 바뀐다. DBWorker가 가방을 읽어 외형을 만드는 규칙(CharacterRepository.EquipmentAsync)과 같다.</summary>
    public void RefreshAppearance()
    {
        int Variant(EquipmentSlotCode slot)
        {
            var itemId = Equipped.FirstOrDefault(value => value.Slot == (byte)slot)?.CharacterItemId ?? 0;
            return itemId == 0 ? 0 : Item(itemId)?.ResourceVariant ?? 0;
        }

        Appearance.Hat = Variant(EquipmentSlotCode.Hat);
        Appearance.Top = Variant(EquipmentSlotCode.Top);
        Appearance.Bottom = Variant(EquipmentSlotCode.Bottom);
        Appearance.Shield = Variant(EquipmentSlotCode.Shield);
        Appearance.Weapon = Variant(EquipmentSlotCode.Weapon);
        Appearance.Version = Equipped.Sum(value => value.Version);
    }

    /// <summary>클라이언트에 보낼 모양. DBWorker가 가방을 보내는 순서(칸, 그림, 코드)를 따른다.</summary>
    public EquipmentStateData ToEquipment(long characterId) => new()
    {
        CharacterId = characterId,
        Items = [.. Items.OrderBy(item => item.Slot).ThenBy(item => item.ResourceVariant).ThenBy(item => item.Code)
            .ThenBy(item => item.CharacterItemId)],
        Equipped = Equipped,
        Appearance = Appearance,
        Gold = Gold,
    };

    private static EquipmentItemData Copy(EquipmentItemData item) => new()
    {
        CharacterItemId = item.CharacterItemId,
        Code = item.Code,
        Slot = item.Slot,
        Name = item.Name,
        ResourceVariant = item.ResourceVariant,
        LimitLevel = item.LimitLevel,
        Rarity = item.Rarity,
        EnhanceLevel = item.EnhanceLevel,
        Attack = item.Attack,
        Defence = item.Defence,
        Quantity = item.Quantity,
        MaxStack = item.MaxStack,
    };

    private static PlayerAppearance Copy(PlayerAppearance appearance) => new()
    {
        BodyType = appearance.BodyType,
        ClassCode = appearance.ClassCode,
        Hat = appearance.Hat,
        Top = appearance.Top,
        Bottom = appearance.Bottom,
        Shield = appearance.Shield,
        Weapon = appearance.Weapon,
        Version = appearance.Version,
        HairStyle = appearance.HairStyle,
    };
}

/// <summary>변경이 메모리에서 성립하는지 판정할 때 쓰는 표들. Field가 기동 때 읽은 것이다.</summary>
public sealed class EconomyRules(StatCatalog stats, SkillCatalog skills, ItemCatalog items)
{
    public ItemCatalog Items => items;

    public long NeedExp(int level) => stats.NeedExp(level);

    public IEnumerable<(int SkillId, int RequiredLevel)> ClassSkills(byte classCode) => skills.ForClass(classCode);
}
