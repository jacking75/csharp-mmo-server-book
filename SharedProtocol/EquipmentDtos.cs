using MemoryPack;

namespace SharedProtocol;

public enum CharacterBodyType : byte
{
    Male = 0,
    Female = 1,
}

public enum CharacterClassCode : byte
{
    Warrior = 0,
    Mage = 1,
    Archer = 2,
}

public enum EquipmentSlotCode : byte
{
    Hat = 0,
    Top = 1,
    Bottom = 2,
    Shield = 3,
    Weapon = 4,
    Accessory = 5,
    Gem = 6,
}

[MemoryPackable]
public partial class PlayerAppearance
{
    [MemoryPackOrder(0)] public byte BodyType { get; set; }
    [MemoryPackOrder(1)] public byte ClassCode { get; set; }
    [MemoryPackOrder(2)] public int Hat { get; set; }
    [MemoryPackOrder(3)] public int Top { get; set; }
    [MemoryPackOrder(4)] public int Bottom { get; set; }
    [MemoryPackOrder(5)] public int Shield { get; set; }
    [MemoryPackOrder(6)] public int Weapon { get; set; }
    [MemoryPackOrder(7)] public long Version { get; set; }
    [MemoryPackOrder(8)] public int HairStyle { get; set; }
}

[MemoryPackable]
public partial class EquipmentItemData
{
    [MemoryPackOrder(0)] public long CharacterItemId { get; set; }
    [MemoryPackOrder(1)] public int Code { get; set; }
    /// <summary>장착할 수 있는 칸. <see cref="NoSlot"/>이면 장착 불가능한 재료 아이템이다.</summary>
    [MemoryPackOrder(2)] public byte Slot { get; set; }
    [MemoryPackOrder(3)] public string Name { get; set; } = string.Empty;
    [MemoryPackOrder(4)] public int ResourceVariant { get; set; }
    [MemoryPackOrder(5)] public int LimitLevel { get; set; }
    [MemoryPackOrder(6)] public int Rarity { get; set; }
    [MemoryPackOrder(7)] public int EnhanceLevel { get; set; }
    [MemoryPackOrder(8)] public int Attack { get; set; }
    [MemoryPackOrder(9)] public int Defence { get; set; }
    /// <summary>보유 수량. 스택 불가능한 아이템은 항상 1이다.</summary>
    [MemoryPackOrder(10)] public int Quantity { get; set; }
    /// <summary>한 칸에 쌓을 수 있는 최대 수량. 1이면 스택할 수 없다.</summary>
    [MemoryPackOrder(11)] public int MaxStack { get; set; }

    public const byte NoSlot = 255;
}

[MemoryPackable]
public partial class EquipmentSlotData
{
    [MemoryPackOrder(0)] public byte Slot { get; set; }
    [MemoryPackOrder(1)] public long CharacterItemId { get; set; }
    [MemoryPackOrder(2)] public long Version { get; set; }
}

[MemoryPackable]
public partial class EquipmentStateData
{
    [MemoryPackOrder(0)] public long CharacterId { get; set; }
    [MemoryPackOrder(1)] public EquipmentItemData[] Items { get; set; } = [];
    [MemoryPackOrder(2)] public EquipmentSlotData[] Equipped { get; set; } = [];
    [MemoryPackOrder(3)] public PlayerAppearance Appearance { get; set; } = new();
    [MemoryPackOrder(4)] public long Gold { get; set; }
}

[MemoryPackable]
public partial class EquipmentInventoryRequest : PacketBase { }

[MemoryPackable]
public partial class EquipmentInventoryResponse : PacketBase
{
    [MemoryPackOrder(3)] public short Result { get; set; }
    [MemoryPackOrder(4)] public EquipmentStateData State { get; set; } = new();
}

[MemoryPackable]
public partial class ChangeEquipmentRequest : PacketBase
{
    [MemoryPackOrder(3)] public string CommandId { get; set; } = string.Empty;
    [MemoryPackOrder(4)] public byte Slot { get; set; }
    [MemoryPackOrder(5)] public long CharacterItemId { get; set; }
    [MemoryPackOrder(6)] public long ExpectedVersion { get; set; }
}

[MemoryPackable]
public partial class ChangeEquipmentResponse : PacketBase
{
    [MemoryPackOrder(3)] public short Result { get; set; }
    [MemoryPackOrder(4)] public string CommandId { get; set; } = string.Empty;
    [MemoryPackOrder(5)] public EquipmentStateData State { get; set; } = new();
}

[MemoryPackable]
public partial class AppearanceChanged : PacketBase
{
    [MemoryPackOrder(3)] public long CharacterId { get; set; }
    [MemoryPackOrder(4)] public PlayerAppearance Appearance { get; set; } = new();
}

public sealed class EquipmentLoadRequest
{
    [MemoryPackOrder(5)] public int WorldId { get; set; }
    [MemoryPackOrder(6)] public long CharacterId { get; set; }
}

public sealed class EquipmentSaveRequest
{
    [MemoryPackOrder(7)] public int WorldId { get; set; }
    [MemoryPackOrder(8)] public long CharacterId { get; set; }
    [MemoryPackOrder(9)] public string CommandId { get; set; } = string.Empty;
    [MemoryPackOrder(10)] public string OwnerId { get; set; } = string.Empty;
    [MemoryPackOrder(11)] public long OwnerEpoch { get; set; }
    [MemoryPackOrder(12)] public byte Slot { get; set; }
    [MemoryPackOrder(13)] public long CharacterItemId { get; set; }
    [MemoryPackOrder(14)] public long ExpectedVersion { get; set; }
}
