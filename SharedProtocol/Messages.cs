using MemoryPack;
using System.Collections.Generic;

namespace SharedProtocol;

// MemoryPack은 [MemoryPackOrder]가 없으면 선언 순서로 배치를 정한다. 그러면 필드를 중간에 하나만
// 끼워 넣어도 그 뒤 전부가 밀려, 옛 클라이언트가 쓰레기 값을 조용히 읽는다(무성 파손).
// 그래서 모든 DTO의 모든 멤버에 번호를 명시한다. 상속받은 타입은 PacketBase의 0~2 다음인 3부터 센다.
//
// 규약: 새 필드는 항상 끝 번호로만 추가한다. 번호를 바꾸거나 지운 번호를 재사용하지 않는다.
// 자세한 것은 docs/network-protocol.md.

[MemoryPackable]
public partial class PacketBase
{
    [MemoryPackOrder(0)] public ushort TotalSize { get; set; }
    [MemoryPackOrder(1)] public ushort Id { get; set; }

    /// <summary>프로토콜 버전. <see cref="PacketHeader.Write"/>가 직렬화 뒤에 덮어쓴다(S04).</summary>
    [MemoryPackOrder(2)] public byte Type { get; set; }
}

[MemoryPackable]
public partial class LoginRequest : PacketBase
{
    [MemoryPackOrder(3)] public long AccountId { get; set; }
    [MemoryPackOrder(4)] public string EnterFieldToken { get; set; } = string.Empty;
}

[MemoryPackable]
public partial class LoginResponse : PacketBase
{
    [MemoryPackOrder(3)] public short Result { get; set; }
}

/// <summary>끊긴 세션을 이어 붙인다. 입장 때 받은 재개 토큰을 그대로 보낸다(N05).</summary>
[MemoryPackable]
public partial class ResumeRequest : PacketBase
{
    [MemoryPackOrder(3)] public long AccountId { get; set; }
    [MemoryPackOrder(4)] public string ResumeToken { get; set; } = string.Empty;
}

[MemoryPackable]
public partial class ResumeResponse : PacketBase
{
    [MemoryPackOrder(3)] public short Result { get; set; }
}

[MemoryPackable]
public partial class ForceCloseNotification : PacketBase
{
    [MemoryPackOrder(3)] public short Result { get; set; }
}

[MemoryPackable]
public partial class FieldEnterResponse : PacketBase
{
    [MemoryPackOrder(3)] public short Result { get; set; }
    [MemoryPackOrder(4)] public long CharacterId { get; set; }
    [MemoryPackOrder(5)] public int WorldId { get; set; }
    [MemoryPackOrder(6)] public int ChannelId { get; set; }
    [MemoryPackOrder(7)] public int MapId { get; set; }
    [MemoryPackOrder(8)] public float SpawnX { get; set; }
    [MemoryPackOrder(9)] public float SpawnY { get; set; }

    /// <summary>맵 자료 버전. 예전에는 스냅샷마다 실려 왔지만 입장 때 한 번이면 충분하다(N04).</summary>
    [MemoryPackOrder(10)] public int MapDataVersion { get; set; }

    /// <summary>끊겼을 때 이 토큰으로 세션을 이어 붙인다. 유효 시간은 서버가 정한다(N05).</summary>
    [MemoryPackOrder(11)] public string ResumeToken { get; set; } = string.Empty;
}

[MemoryPackable]
public partial class LeaveFieldRequest : PacketBase { }

[MemoryPackable]
public partial class LeaveFieldResponse : PacketBase
{
    [MemoryPackOrder(3)] public short Result { get; set; }
}

[MemoryPackable]
public partial class MoveInput : PacketBase
{
    [MemoryPackOrder(3)] public uint Sequence { get; set; }
    [MemoryPackOrder(4)] public sbyte DirectionX { get; set; }
    [MemoryPackOrder(5)] public sbyte DirectionY { get; set; }
}

[MemoryPackable]
public partial class AttackNpcRequest : PacketBase
{
    [MemoryPackOrder(3)] public long NpcId { get; set; }
}

[MemoryPackable]
public partial class MapChanged : PacketBase
{
    [MemoryPackOrder(3)] public int MapId { get; set; }
    [MemoryPackOrder(4)] public int MapDataVersion { get; set; }
    [MemoryPackOrder(5)] public long RouteEpoch { get; set; }
    [MemoryPackOrder(6)] public float SpawnX { get; set; }
    [MemoryPackOrder(7)] public float SpawnY { get; set; }
}

[MemoryPackable]
public partial class GatewayHello : PacketBase
{
    [MemoryPackOrder(3)] public int ProtocolVersion { get; set; }
    [MemoryPackOrder(4)] public int MapDataVersion { get; set; }
    [MemoryPackOrder(5)] public string GatewayInstanceId { get; set; } = string.Empty;
    [MemoryPackOrder(6)] public int WorldId { get; set; }
    [MemoryPackOrder(7)] public string InternalKey { get; set; } = string.Empty;
}

[MemoryPackable]
public partial class FieldHello : PacketBase
{
    [MemoryPackOrder(3)] public short Result { get; set; }
    [MemoryPackOrder(4)] public string FieldInstanceId { get; set; } = string.Empty;
    [MemoryPackOrder(5)] public int WorldId { get; set; }
    [MemoryPackOrder(6)] public int[] ServedMapIds { get; set; } = [];
}

[MemoryPackable]
public partial class ForwardMoveInput : PacketBase
{
    [MemoryPackOrder(3)] public string SessionId { get; set; } = string.Empty;
    [MemoryPackOrder(4)] public string AdmissionId { get; set; } = string.Empty;
    [MemoryPackOrder(5)] public long RouteEpoch { get; set; }
    [MemoryPackOrder(6)] public MoveInput Input { get; set; } = new();
}

[MemoryPackable]
public partial class ForwardPublicPacket : PacketBase
{
    [MemoryPackOrder(3)] public string SessionId { get; set; } = string.Empty;
    [MemoryPackOrder(4)] public string AdmissionId { get; set; } = string.Empty;
    [MemoryPackOrder(5)] public long RouteEpoch { get; set; }
    [MemoryPackOrder(6)] public byte[] PublicPacket { get; set; } = [];
}

[MemoryPackable]
public partial class ForwardClientPacket : PacketBase
{
    [MemoryPackOrder(3)] public string SessionId { get; set; } = string.Empty;
    [MemoryPackOrder(4)] public string AdmissionId { get; set; } = string.Empty;
    [MemoryPackOrder(5)] public long RouteEpoch { get; set; }
    [MemoryPackOrder(6)] public byte[] PublicPacket { get; set; } = [];
}

[MemoryPackable]
public partial class LinkPing : PacketBase
{
    [MemoryPackOrder(3)] public long Sequence { get; set; }
}

[MemoryPackable]
public partial class LinkPong : PacketBase
{
    [MemoryPackOrder(3)] public long Sequence { get; set; }
}

[MemoryPackable]
public partial class FieldTransferRequest : PacketBase
{
    [MemoryPackOrder(3)] public string TransferId { get; set; } = string.Empty;
    [MemoryPackOrder(4)] public string SessionId { get; set; } = string.Empty;
    [MemoryPackOrder(5)] public string AdmissionId { get; set; } = string.Empty;
    [MemoryPackOrder(6)] public long RouteEpoch { get; set; }
    [MemoryPackOrder(7)] public int SourceMapId { get; set; }
    [MemoryPackOrder(8)] public int TargetMapId { get; set; }
    [MemoryPackOrder(9)] public float TargetX { get; set; }
    [MemoryPackOrder(10)] public float TargetY { get; set; }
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
    /// <summary>이 입장을 들고 있는 클라이언트 세션. 재접속하면 새 세션 ID로 바뀐다(N05).</summary>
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

/// <summary>끊겼던 클라이언트가 새 연결로 돌아왔다. Field는 세션 ID만 갈아 끼우고 시야를 처음부터 다시 보낸다(N05).</summary>
public sealed class FieldResumeRequest
{
    public string GatewayInstanceId { get; set; } = string.Empty;
    public string AdmissionId { get; set; } = string.Empty;
    public string SessionId { get; set; } = string.Empty;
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

public sealed class FieldTransferPrepareRequest
{
    public string TransferId { get; set; } = string.Empty;
    public int WorldId { get; set; }
    public int TargetMapId { get; set; }
}

public sealed class FieldTransferCommitRequest
{
    public string TransferId { get; set; } = string.Empty;
    public string GatewayInstanceId { get; set; } = string.Empty;
    public string SessionId { get; set; } = string.Empty;
    public string AdmissionId { get; set; } = string.Empty;
    public long RouteEpoch { get; set; }
    public int TargetMapId { get; set; }
    public float TargetX { get; set; }
    public float TargetY { get; set; }
    public long AccountId { get; set; }
    public long CharacterId { get; set; }
    public string NickName { get; set; } = string.Empty;
    public int WorldId { get; set; }
    public int ChannelId { get; set; }
}
