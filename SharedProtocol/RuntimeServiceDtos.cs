namespace SharedProtocol;

public sealed class RuntimeAcquireRequest { public int WorldId { get; set; } public string RequestId { get; set; } = string.Empty; public long CharacterId { get; set; } public string OwnerId { get; set; } = string.Empty; }
public sealed class RuntimeSaveRequest { public int WorldId { get; set; } public string RequestId { get; set; } = string.Empty; public long CharacterId { get; set; } public string OwnerId { get; set; } = string.Empty; public long OwnerEpoch { get; set; } public long ExpectedVersion { get; set; } public int MapId { get; set; } public float PositionX { get; set; } public float PositionY { get; set; } }
public sealed class RuntimeLeaseRequest { public int WorldId { get; set; } public string RequestId { get; set; } = string.Empty; public long CharacterId { get; set; } public string OwnerId { get; set; } = string.Empty; public long OwnerEpoch { get; set; } }
public sealed class OperationResultRequest { public int WorldId { get; set; } public string RequestId { get; set; } = string.Empty; }
public sealed class RuntimeData { public int MapId { get; set; } public float PositionX { get; set; } public float PositionY { get; set; } public long StateVersion { get; set; } public long OwnerEpoch { get; set; } public int Level { get; set; } public EquipmentStateData Equipment { get; set; } }
