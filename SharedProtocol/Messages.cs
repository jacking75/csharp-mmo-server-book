using MemoryPack;
using System.Collections.Generic;

namespace SharedProtocol;

[MemoryPackable]
public partial class PacketBase
{
    public ushort TotalSize { get; set; }
    public ushort Id { get; set; }
    public byte Type { get; set; }
}

[MemoryPackable]
public partial class LoginRequest : PacketBase
{
    public long AccountId { get; set; }
    public string EnterFieldToken { get; set; }
}

[MemoryPackable]
public partial class LoginResponse : PacketBase
{
    public short Result { get; set; }
}

[MemoryPackable]
public partial class ForceCloseNotification : PacketBase
{
    public short Result { get; set; }
}

[MemoryPackable]
public partial class FieldEnterResponse : PacketBase
{
    public short Result { get; set; }
    public long CharacterId { get; set; }
    public int WorldId { get; set; }
    public int ChannelId { get; set; }
    public int MapId { get; set; }
    public float SpawnX { get; set; }
    public float SpawnY { get; set; }
}

[MemoryPackable]
public partial class LeaveFieldRequest : PacketBase { }

[MemoryPackable]
public partial class LeaveFieldResponse : PacketBase { public short Result { get; set; } }

[MemoryPackable]
public partial class MoveInput : PacketBase { public uint Sequence { get; set; } public sbyte DirectionX { get; set; } public sbyte DirectionY { get; set; } }

[MemoryPackable]
public partial class PlayerSnapshot
{
    public long CharacterId { get; set; }
    public string NickName { get; set; } = string.Empty;
    public float X { get; set; }
    public float Y { get; set; }
    public byte Facing { get; set; }
    public uint LastProcessedInputSequence { get; set; }
    public PlayerAppearance Appearance { get; set; } = new();
    public int Hp { get; set; }
    public int MaxHp { get; set; }
    public int Level { get; set; }
    /// <summary>죽어 있으면 true다. 죽은 동안에는 입력이 무시된다.</summary>
    public bool Dead { get; set; }
    /// <summary>걸려 있는 버프. 종류마다 최대 한 개다.</summary>
    public PlayerBuffData[] Buffs { get; set; } = [];
}

[MemoryPackable]
public partial class WorldSnapshot : PacketBase
{
    public int MapId { get; set; }
    public int MapDataVersion { get; set; }
    public long RouteEpoch { get; set; }
    public long ServerTick { get; set; }
    public PlayerSnapshot[] Players { get; set; } = [];
    public NpcSnapshot[] Npcs { get; set; } = [];
}

[MemoryPackable]
public partial class NpcSnapshot { public long NpcId { get; set; } public float X { get; set; } public float Y { get; set; } public byte Facing { get; set; } public int Hp { get; set; } public int MaxHp { get; set; } }

[MemoryPackable]
public partial class AttackNpcRequest : PacketBase { public long NpcId { get; set; } }

[MemoryPackable]
public partial class MapChanged : PacketBase
{
    public int MapId { get; set; }
    public int MapDataVersion { get; set; }
    public long RouteEpoch { get; set; }
    public float SpawnX { get; set; }
    public float SpawnY { get; set; }
}

[MemoryPackable]
public partial class GatewayHello : PacketBase
{
    public int ProtocolVersion { get; set; }
    public int MapDataVersion { get; set; }
    public string GatewayInstanceId { get; set; } = string.Empty;
    public int WorldId { get; set; }
    public string InternalKey { get; set; } = string.Empty;
}

[MemoryPackable]
public partial class FieldHello : PacketBase
{
    public short Result { get; set; }
    public string FieldInstanceId { get; set; } = string.Empty;
    public int WorldId { get; set; }
    public int[] ServedMapIds { get; set; } = [];
}

[MemoryPackable]
public partial class ForwardMoveInput : PacketBase
{
    public string SessionId { get; set; } = string.Empty;
    public string AdmissionId { get; set; } = string.Empty;
    public long RouteEpoch { get; set; }
    public MoveInput Input { get; set; } = new();
}

[MemoryPackable]
public partial class ForwardPublicPacket : PacketBase
{
    public string SessionId { get; set; } = string.Empty;
    public string AdmissionId { get; set; } = string.Empty;
    public long RouteEpoch { get; set; }
    public byte[] PublicPacket { get; set; } = [];
}

[MemoryPackable]
public partial class ForwardClientPacket : PacketBase
{
    public string SessionId { get; set; } = string.Empty;
    public string AdmissionId { get; set; } = string.Empty;
    public long RouteEpoch { get; set; }
    public byte[] PublicPacket { get; set; } = [];
}

[MemoryPackable]
public partial class LinkPing : PacketBase { public long Sequence { get; set; } }

[MemoryPackable]
public partial class LinkPong : PacketBase { public long Sequence { get; set; } }

[MemoryPackable]
public partial class FieldTransferRequest : PacketBase
{
    public string TransferId { get; set; } = string.Empty;
    public string SessionId { get; set; } = string.Empty;
    public string AdmissionId { get; set; } = string.Empty;
    public long RouteEpoch { get; set; }
    public int SourceMapId { get; set; }
    public int TargetMapId { get; set; }
    public float TargetX { get; set; }
    public float TargetY { get; set; }
}

public enum FieldAdmissionResult
{
    None = 0,
    InvalidRequest = 1,
    WorldOrChannelMismatch = 2,
    AlreadyAdmitted = 3,
    Full = 4,
}

public sealed class FieldJoinRequest
{
    public string SessionId { get; set; } = string.Empty;
    public string GatewayInstanceId { get; set; } = string.Empty;
    public string AdmissionId { get; set; } = string.Empty;
    public long AccountId { get; set; }
    public long CharacterId { get; set; }
    public string NickName { get; set; } = string.Empty;
    public int WorldId { get; set; }
    public int ChannelId { get; set; }
    public int MapId { get; set; }
    public string AccountAdmissionId { get; set; } = string.Empty;
    public long RouteEpoch { get; set; }
}

public sealed class FieldJoinResponse
{
    public int Result { get; set; }
    public string GatewayInstanceId { get; set; } = string.Empty;
    public string AdmissionId { get; set; } = string.Empty;
    public long CharacterId { get; set; }
    public int WorldId { get; set; }
    public int ChannelId { get; set; }
    public int MapId { get; set; }
    public float SpawnX { get; set; }
    public float SpawnY { get; set; }
}

public sealed class FieldLeaveRequest
{
    public string GatewayInstanceId { get; set; } = string.Empty;
    public string AdmissionId { get; set; } = string.Empty;
}

public sealed class FieldRenewRequest
{
    public string GatewayInstanceId { get; set; } = string.Empty;
    public List<string> AdmissionIds { get; set; } = [];
}

public sealed class FieldRenewResponse
{
    public int Result { get; set; }
    public List<string> RenewedAdmissionIds { get; set; } = [];
    public List<string> MissingAdmissionIds { get; set; } = [];
}

public sealed class FieldTransferPrepareRequest { public string TransferId { get; set; } = string.Empty; public int WorldId { get; set; } public int TargetMapId { get; set; } }
public sealed class FieldTransferCommitRequest { public string TransferId { get; set; } = string.Empty; public string GatewayInstanceId { get; set; } = string.Empty; public string SessionId { get; set; } = string.Empty; public string AdmissionId { get; set; } = string.Empty; public long RouteEpoch { get; set; } public int TargetMapId { get; set; } public float TargetX { get; set; } public float TargetY { get; set; } public long AccountId { get; set; } public long CharacterId { get; set; } public string NickName { get; set; } = string.Empty; public int WorldId { get; set; } public int ChannelId { get; set; } }
