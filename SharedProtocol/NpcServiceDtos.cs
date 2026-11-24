using System.Collections.Generic;

namespace SharedProtocol;

/// <summary>NPC 소유권 요청. <see cref="MapId"/> 가 곧 소유 단위다 — 예전에는 월드 하나가 통째로 단위였다.</summary>
public sealed class NpcLeaseRequest
{
    public int WorldId { get; set; }
    public int MapId { get; set; }
    public string RequestId { get; set; } = string.Empty;
    public string OwnerId { get; set; } = string.Empty;
    public long OwnerEpoch { get; set; }
}

public sealed class NpcOwnerData
{
    public string OwnerId { get; set; } = string.Empty;
    public long OwnerEpoch { get; set; }
}

public sealed class NpcSpawnData
{
    public long NpcId { get; set; }
    public int MapId { get; set; }
    public int NpcTypeId { get; set; }
    public float SpawnX { get; set; }
    public float SpawnY { get; set; }
    public float PatrolX { get; set; }
    public float PatrolY { get; set; }
    public float MoveSpeed { get; set; }
    public float PositionX { get; set; }
    public float PositionY { get; set; }
    public byte PatrolTarget { get; set; }
    public long StateVersion { get; set; }
}

public sealed class NpcLoadData
{
    public List<NpcSpawnData> Npcs { get; set; } = [];
    public long OwnerEpoch { get; set; }
}

public sealed class NpcSaveRequest
{
    public int WorldId { get; set; }
    public int MapId { get; set; }
    public string RequestId { get; set; } = string.Empty;
    public string OwnerId { get; set; } = string.Empty;
    public long OwnerEpoch { get; set; }
    public List<NpcStateData> Npcs { get; set; } = [];
}

public sealed class NpcStateData
{
    public long NpcId { get; set; }
    public float PositionX { get; set; }
    public float PositionY { get; set; }
    public byte PatrolTarget { get; set; }
    public long ExpectedVersion { get; set; }
    public long StateVersion { get; set; }
}

public sealed class NpcSaveData
{
    public List<NpcStateData> Npcs { get; set; } = [];
}
