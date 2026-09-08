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
    public byte BodyType { get; set; }
    public byte ClassCode { get; set; }
    public int Hat { get; set; }
    public int Top { get; set; }
    public int Bottom { get; set; }
    public int Shield { get; set; }
    public int Weapon { get; set; }
    public long Version { get; set; }
}

[MemoryPackable]
public partial class EquipmentItemData
{
    public long CharacterItemId { get; set; }
    public int Code { get; set; }
    public byte Slot { get; set; }
    public string Name { get; set; } = string.Empty;
    public int ResourceVariant { get; set; }
    public int LimitLevel { get; set; }
    public int Rarity { get; set; }
    public int EnhanceLevel { get; set; }
}

[MemoryPackable]
public partial class EquipmentSlotData
{
    public byte Slot { get; set; }
    public long CharacterItemId { get; set; }
    public long Version { get; set; }
}

[MemoryPackable]
public partial class EquipmentStateData
{
    public long CharacterId { get; set; }
    public EquipmentItemData[] Items { get; set; } = [];
    public EquipmentSlotData[] Equipped { get; set; } = [];
    public PlayerAppearance Appearance { get; set; } = new();
    public long Gold { get; set; }
}

[MemoryPackable]
public partial class EquipmentInventoryRequest : PacketBase { }

[MemoryPackable]
public partial class EquipmentInventoryResponse : PacketBase
{
    public short Result { get; set; }
    public EquipmentStateData State { get; set; } = new();
}

[MemoryPackable]
public partial class ChangeEquipmentRequest : PacketBase
{
    public string CommandId { get; set; } = string.Empty;
    public byte Slot { get; set; }
    public long CharacterItemId { get; set; }
    public long ExpectedVersion { get; set; }
}

[MemoryPackable]
public partial class ChangeEquipmentResponse : PacketBase
{
    public short Result { get; set; }
    public string CommandId { get; set; } = string.Empty;
    public EquipmentStateData State { get; set; } = new();
}

[MemoryPackable]
public partial class AppearanceChanged : PacketBase
{
    public long CharacterId { get; set; }
    public PlayerAppearance Appearance { get; set; } = new();
}

public sealed class EquipmentLoadRequest
{
    public int WorldId { get; set; }
    public long CharacterId { get; set; }
}

public sealed class EquipmentSaveRequest
{
    public int WorldId { get; set; }
    public long CharacterId { get; set; }
    public string CommandId { get; set; } = string.Empty;
    public string OwnerId { get; set; } = string.Empty;
    public long OwnerEpoch { get; set; }
    public byte Slot { get; set; }
    public long CharacterItemId { get; set; }
    public long ExpectedVersion { get; set; }
}
