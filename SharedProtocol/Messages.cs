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

/// <summary>
/// 클라이언트가 임시 공개키를 내민다(P01). 손교환의 첫 줄이고 평문으로 나간다.
/// </summary>
[MemoryPackable]
public partial class SecureHandshakeRequest : PacketBase
{
    /// <summary>임시 ECDH 공개키(SubjectPublicKeyInfo). 연결마다 새로 만든다.</summary>
    [MemoryPackOrder(3)] public byte[] PublicKey { get; set; } = [];
}

/// <summary>
/// 서버가 자기 임시 공개키와 인증서, 그리고 손교환 전문 서명을 돌려준다(P01).
/// 클라이언트는 지문으로 인증서를 알아본 뒤 서명을 검증한다.
/// </summary>
[MemoryPackable]
public partial class SecureHandshakeResponse : PacketBase
{
    [MemoryPackOrder(3)] public short Result { get; set; }
    [MemoryPackOrder(4)] public byte[] PublicKey { get; set; } = [];

    /// <summary>서버 인증서(DER). 클라이언트가 들고 있는 지문과 대조한다.</summary>
    [MemoryPackOrder(5)] public byte[] Certificate { get; set; } = [];

    /// <summary>클라이언트 공개키 + 서버 공개키에 대한 서명.</summary>
    [MemoryPackOrder(6)] public byte[] Signature { get; set; } = [];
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

/// <summary>채팅 한 줄을 보낸다(C01). 범위와 대상 해석은 Gateway가 한다.</summary>
[MemoryPackable]
public partial class ChatRequest : PacketBase
{
    [MemoryPackOrder(3)] public byte Channel { get; set; }

    /// <summary>귓속말 대상 닉네임. 다른 범위에서는 비어 있다.</summary>
    [MemoryPackOrder(4)] public string Target { get; set; } = string.Empty;

    [MemoryPackOrder(5)] public string Message { get; set; } = string.Empty;
}

/// <summary>받은 채팅 한 줄(C01).</summary>
[MemoryPackable]
public partial class ChatMessage : PacketBase
{
    [MemoryPackOrder(3)] public byte Channel { get; set; }
    [MemoryPackOrder(4)] public string SenderName { get; set; } = string.Empty;
    [MemoryPackOrder(5)] public string Message { get; set; } = string.Empty;
}

/// <summary>파티 명령(C02). 대상은 닉네임으로 지정한다 — 클라이언트가 캐릭터 번호를 알 필요가 없다.</summary>
[MemoryPackable]
public partial class PartyCommandRequest : PacketBase
{
    [MemoryPackOrder(3)] public byte Command { get; set; }
    [MemoryPackOrder(4)] public string Target { get; set; } = string.Empty;
}

/// <summary>파티 상태(C02). 목록이 바뀔 때마다 파티원 전원에게 간다. 파티가 없으면 Members가 비어 있다.</summary>
[MemoryPackable]
public partial class PartyStateNotice : PacketBase
{
    [MemoryPackOrder(3)] public short Result { get; set; }
    [MemoryPackOrder(4)] public long LeaderCharacterId { get; set; }
    [MemoryPackOrder(5)] public PartyMemberEntry[] Members { get; set; } = [];
}

[MemoryPackable]
public partial class PartyMemberEntry
{
    [MemoryPackOrder(0)] public long CharacterId { get; set; }
    [MemoryPackOrder(1)] public string Name { get; set; } = string.Empty;
}

/// <summary>초대가 왔다(C02). 받은 쪽은 Accept 또는 Decline 으로 답한다.</summary>
[MemoryPackable]
public partial class PartyInviteNotice : PacketBase
{
    [MemoryPackOrder(3)] public string InviterName { get; set; } = string.Empty;
}

/// <summary>운영 공지(O05). 월드 전체 또는 전 월드에 뿌린다.</summary>
[MemoryPackable]
public partial class ServerNotice : PacketBase
{
    [MemoryPackOrder(3)] public string Message { get; set; } = string.Empty;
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

    /// <summary>도착한 채널(P14). 채널을 바꾸면 맵은 그대로이므로 이 값만 달라진다.</summary>
    [MemoryPackOrder(8)] public int ChannelId { get; set; }
}

/// <summary>
/// 게임 안에서 채널을 바꿔 달라(P14). 맵은 그대로고 같은 맵의 다른 사본으로 옮긴다.
///
/// 전이 절차(prepare -> commit -> activate)를 그대로 탄다 — 다른 프로세스로 옮겨 가는 것은
/// 맵을 넘는 것과 똑같기 때문이다. 다른 점은 도착지 맵이 지금 맵과 같다는 것뿐이다.
/// </summary>
[MemoryPackable]
public partial class ChannelChangeRequest : PacketBase
{
    [MemoryPackOrder(3)] public int ChannelId { get; set; }
}

[MemoryPackable]
public partial class ChannelChangeResponse : PacketBase
{
    [MemoryPackOrder(3)] public short Result { get; set; }

    /// <summary>성공하면 도착한 채널, 실패하면 그대로 남은 채널이다.</summary>
    [MemoryPackOrder(4)] public int ChannelId { get; set; }
}

/// <summary>채널 변경의 결과(P14).</summary>
public enum ChannelChangeResult
{
    None = 0,

    /// <summary>번호가 0 이하이거나 지금 서 있는 채널과 같다.</summary>
    InvalidRequest = 1,

    /// <summary>그 채널을 맡은 Field 가 지금 떠 있지 않다.</summary>
    ChannelNotFound = 2,

    /// <summary>죽었거나 이미 전이 중이라 지금은 옮길 수 없다.</summary>
    Busy = 3,

    /// <summary>인스턴스 맵이다. 그쪽 자리는 파티 단위로 서버가 배정하므로 사람이 고르지 않는다(X01).</summary>
    NotAllowedHere = 4,

    /// <summary>도착 채널이 정원을 넘겼거나 전이가 중간에 실패했다.</summary>
    Failed = 5,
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

    /// <summary>이 Field 가 맡은 채널(X01). 같은 맵을 여러 Field 가 나눠 맡으므로 맵 번호만으로는 링크를 구분할 수 없다.</summary>
    [MemoryPackOrder(7)] public int ChannelId { get; set; }
}

[MemoryPackable]
public partial class ForwardMoveInput : PacketBase
{
    [MemoryPackOrder(3)] public string SessionId { get; set; } = string.Empty;
    [MemoryPackOrder(4)] public string AdmissionId { get; set; } = string.Empty;
    [MemoryPackOrder(5)] public long RouteEpoch { get; set; }
    [MemoryPackOrder(6)] public MoveInput Input { get; set; } = new();
}

// ForwardPublicPacket — 폐기(P15). Field -> Gateway 전달 프레임은 이제 손으로 짠 배치를 쓴다.
// 이유는 SharedProtocol/ForwardPublicFrame.cs 에 있다. 패킷 번호(2011)는 그대로다.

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

    /// <summary>
    /// 도착할 채널(P14). 0이면 맵 종류가 정한다 — 보통 맵은 지금 채널을 잇고 인스턴스 맵은 자리를 배정받는다.
    /// 사람이 채널을 고른 경우에만 값이 들어오고, 그때는 Gateway 가 그 번호를 그대로 쓴다.
    /// </summary>
    [MemoryPackOrder(11)] public int TargetChannelId { get; set; }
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

/// <summary>
/// 이 입장의 주인 Gateway 를 바꾼다(P03). 내려가는 Gateway 가 남긴 기록을 집은 쪽이 보낸다.
/// 캐릭터는 월드에 그대로 있으므로 저장도 재입장도 없다.
/// </summary>
public sealed class FieldHandoverRequest
{
    public string PreviousGatewayInstanceId { get; set; } = string.Empty;
    public string GatewayInstanceId { get; set; } = string.Empty;
    public string AdmissionId { get; set; } = string.Empty;
    public string SessionId { get; set; } = string.Empty;
}

/// <summary>Field가 들고 있는 캐릭터 사본을 DB에서 다시 읽는다(O05).</summary>
public sealed class FieldRefreshRequest
{
    public string GatewayInstanceId { get; set; } = string.Empty;
    public string AdmissionId { get; set; } = string.Empty;
}

/// <summary>운영 명령으로 캐릭터를 같은 맵 안의 다른 좌표로 옮긴다(O05).</summary>
public sealed class FieldTeleportRequest
{
    public string GatewayInstanceId { get; set; } = string.Empty;
    public string AdmissionId { get; set; } = string.Empty;
    public int MapId { get; set; }
    public float X { get; set; }
    public float Y { get; set; }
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

    /// <summary>도착할 채널(X01). 받는 Field 가 자기 채널인지 확인한다 — 아니면 예약만 쌓이고 입장은 거절된다.</summary>
    public int TargetChannelId { get; set; }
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
