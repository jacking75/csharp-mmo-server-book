using System.Collections.Generic;
using MemoryPack;

namespace SharedProtocol;

/// <summary>스킬이 무엇을 하는지. 값마다 서버가 처리하는 방식이 정해져 있다.</summary>
public enum SkillKind : byte
{
    Damage = 0, // 대상에게 피해를 준다
    Heal = 1,   // 자신의 HP를 회복한다
    Buff = 2,   // 일정 시간 동안 자신을 강화한다
}

public enum SkillTarget : byte
{
    Enemy = 0, // NPC를 지정해야 한다
    Self = 1,  // 대상 없이 자신에게 건다
}

/// <summary>버프가 무엇을 올려 주는지. 값은 백분율(%)로 해석한다.</summary>
public enum SkillBuffKind : byte
{
    None = 0,
    AttackPower = 1, // 스킬 피해량 증가
    MoveSpeed = 2,   // 이동 속도 증가
    Defense = 3,     // 받는 피해 감소
}

/// <summary>
/// 스킬 한 개의 정의다. 값은 모두 Master DB의 Skill 표에서 온다.
/// 표의 값만 바꿔도 다른 스킬이 되고 행을 추가하면 새 스킬이 생긴다.
/// </summary>
[MemoryPackable]
public partial class SkillData
{
    public int SkillId { get; set; }
    public string Name { get; set; } = string.Empty;
    /// <summary>이 스킬을 쓸 수 있는 직업. <see cref="AllClasses"/>면 모든 직업이 쓴다.</summary>
    public byte ClassCode { get; set; }
    public byte Kind { get; set; }
    public byte Target { get; set; }
    /// <summary>피해량 또는 회복량.</summary>
    public int Power { get; set; }
    /// <summary>대상까지 허용하는 거리(픽셀).</summary>
    public float Range { get; set; }
    public int CooldownMs { get; set; }
    /// <summary>버프 지속 시간(밀리초). 버프가 아니면 0이다.</summary>
    public int DurationMs { get; set; }
    public byte BuffKind { get; set; }
    /// <summary>버프 증가량(%).</summary>
    public int BuffValue { get; set; }
    public int RequiredLevel { get; set; }

    public const byte AllClasses = 255;

    /// <summary>이 스킬을 쓸 수 있는 직업·레벨인지.</summary>
    public bool Allows(byte classCode, int level)
        => (ClassCode == AllClasses || ClassCode == classCode) && level >= RequiredLevel;
}

/// <summary>캐릭터에게 걸려 있는 버프 한 개.</summary>
[MemoryPackable]
public partial class PlayerBuffData
{
    public int SkillId { get; set; }
    public byte BuffKind { get; set; }
    public int Value { get; set; }
    public int RemainMs { get; set; }
}

[MemoryPackable]
public partial class SkillListRequest : PacketBase { }

[MemoryPackable]
public partial class SkillListResponse : PacketBase
{
    public short Result { get; set; }
    public SkillData[] Skills { get; set; } = [];
}

[MemoryPackable]
public partial class UseSkillRequest : PacketBase
{
    public int SkillId { get; set; }
    /// <summary>대상 NPC. 자신에게 거는 스킬이면 0이다.</summary>
    public long TargetNpcId { get; set; }
}

[MemoryPackable]
public partial class SkillUsed : PacketBase
{
    public long CharacterId { get; set; }
    public int SkillId { get; set; }
    public long TargetNpcId { get; set; }
    public short Result { get; set; }
    /// <summary>준 피해 또는 회복한 양.</summary>
    public int Amount { get; set; }
    public int CooldownMs { get; set; }
}

public enum SkillUseResult : short
{
    None = 0,
    UnknownSkill = 1,
    NotLearned = 2,
    Cooling = 3,
    NoTarget = 4,
    OutOfRange = 5,
    Failed = 6,
}

/// <summary>DBWorker에서 스킬 정의를 읽어올 때 쓰는 요청·응답이다.</summary>
public sealed class SkillCatalogRequest
{
    public int WorldId { get; set; }
}

public sealed class SkillCatalogData
{
    public List<SkillData> Skills { get; set; } = [];
}
