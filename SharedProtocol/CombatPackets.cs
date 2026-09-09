using MemoryPack;

namespace SharedProtocol;

/// <summary>HP가 0이 되어 사망했다. 같은 맵 전체에 보낸다.</summary>
[MemoryPackable]
public partial class PlayerDied : PacketBase
{
    public long CharacterId { get; set; }
    /// <summary>죽인 NPC. 없으면 0이다.</summary>
    public long KillerNpcId { get; set; }
    /// <summary>부활 요청을 받아 주기까지 남은 시간.</summary>
    public int ReviveWaitMs { get; set; }
}

/// <summary>부활은 자동이 아니라 클라이언트가 요청한다. 서버가 대기 시간을 확인한다.</summary>
[MemoryPackable]
public partial class ReviveRequest : PacketBase { }

[MemoryPackable]
public partial class PlayerRevived : PacketBase
{
    public short Result { get; set; }
    public long CharacterId { get; set; }
    public int Hp { get; set; }
    public float X { get; set; }
    public float Y { get; set; }
}

public enum ReviveResult : short
{
    None = 0,
    NotDead = 1,
    TooEarly = 2,
}

/// <summary>레벨·경험치·골드와 합산이 끝난 최종 능력치. 입장·보상·레벨업·장비 변경 때 시전자에게만 보낸다.</summary>
[MemoryPackable]
public partial class CharacterProgress : PacketBase
{
    public long CharacterId { get; set; }
    public int Level { get; set; }
    public long Exp { get; set; }
    /// <summary>다음 레벨까지 필요한 경험치. 최고 레벨이면 0이다.</summary>
    public long NeedExp { get; set; }
    public long Gold { get; set; }
    public int MaxHp { get; set; }
    public int Attack { get; set; }
    public int Defence { get; set; }
}

/// <summary>NPC가 죽었다. 같은 맵 전체에 보낸다. 보상 값은 처치자에게만 의미가 있다.</summary>
[MemoryPackable]
public partial class NpcKilled : PacketBase
{
    public long NpcId { get; set; }
    public long KillerCharacterId { get; set; }
    public int Exp { get; set; }
    public int Gold { get; set; }
    public int[] ItemCodes { get; set; } = [];
    /// <summary>인벤토리가 가득 차 드롭을 못 받았으면 true다.</summary>
    public bool InventoryFull { get; set; }
    public int RespawnMs { get; set; }
}

[MemoryPackable]
public partial class DiscardItemRequest : PacketBase
{
    public string CommandId { get; set; } = string.Empty;
    public long CharacterItemId { get; set; }
}

[MemoryPackable]
public partial class DiscardItemResponse : PacketBase
{
    public short Result { get; set; }
    public string CommandId { get; set; } = string.Empty;
    public EquipmentStateData State { get; set; } = new();
}
