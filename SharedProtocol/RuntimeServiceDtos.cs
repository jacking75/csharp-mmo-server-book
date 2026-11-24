using System.Collections.Generic;

namespace SharedProtocol;

public sealed class RuntimeAcquireRequest
{
    public int WorldId { get; set; }
    public string RequestId { get; set; } = string.Empty;
    public long CharacterId { get; set; }
    public string OwnerId { get; set; } = string.Empty;
}

public sealed class RuntimeSaveRequest
{
    public int WorldId { get; set; }
    public string RequestId { get; set; } = string.Empty;
    public long CharacterId { get; set; }
    public string OwnerId { get; set; } = string.Empty;
    public long OwnerEpoch { get; set; }
    public long ExpectedVersion { get; set; }
    public int MapId { get; set; }
    public float PositionX { get; set; }
    public float PositionY { get; set; }
    public int Hp { get; set; }
    public long DeadAtUnixMs { get; set; }
}

public sealed class RuntimeLeaseRequest
{
    public int WorldId { get; set; }
    public string RequestId { get; set; } = string.Empty;
    public long CharacterId { get; set; }
    public string OwnerId { get; set; } = string.Empty;
    public long OwnerEpoch { get; set; }
}

public sealed class OperationResultRequest
{
    public int WorldId { get; set; }
    public string RequestId { get; set; } = string.Empty;
}

/// <summary>
/// 입장할 때 DB에서 가져오는 캐릭터의 살아 있는 상태다.
/// HP와 사망 시각까지 여기 담기므로 재접속해도 죽은 상태와 남은 HP가 그대로 이어진다.
/// </summary>
public sealed class RuntimeData
{
    public int MapId { get; set; }
    public float PositionX { get; set; }
    public float PositionY { get; set; }
    public long StateVersion { get; set; }
    public long OwnerEpoch { get; set; }
    public int Level { get; set; }
    public long Exp { get; set; }
    public long Gold { get; set; }
    /// <summary>저장된 HP. 0 이하면 아직 한 번도 저장한 적이 없다는 뜻이라 최대치로 채운다.</summary>
    public int Hp { get; set; }
    /// <summary>사망 시각(Unix ms). 0이면 살아 있다.</summary>
    public long DeadAtUnixMs { get; set; }
    /// <summary>이 캐릭터가 습득한 스킬.</summary>
    public List<int> LearnedSkillIds { get; set; } = [];
    public EquipmentStateData? Equipment { get; set; }
}
