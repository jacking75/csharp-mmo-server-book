namespace SharedProtocol;

/// <summary>
/// 클라이언트와 서버가 주고받는 패킷의 번호다. 할당 규칙과 폐기 이력은 docs/network-protocol.md에 있다.
///
/// 규칙 두 가지만 지키면 된다.
///   1. 한 번 쓴 번호는 다시 쓰지 않는다. 폐기한 번호는 아래에 주석으로 남긴다.
///   2. 클라이언트는 모르는 번호를 받으면 무시한다. 그래야 서버가 먼저 새 패킷을 보내도 옛 클라이언트가 죽지 않는다(S04).
/// </summary>
public enum PacketId : ushort
{
    LoginRequest = 1002,
    LoginResponse = 1003,
    ForceClose = 1005,

    /// <summary>끊긴 세션을 이어 붙인다. 로그인부터 다시 하지 않는다(N05).</summary>
    ResumeRequest = 1006,
    ResumeResponse = 1007,

    FieldEnterResponse = 1101,
    LeaveFieldRequest = 1102,
    LeaveFieldResponse = 1103,
    MoveInput = 1201,

    // 1202 WorldSnapshot — 폐기. 맵 전체 상태를 100ms마다 통째로 보내던 패킷이다.
    // EntityEnter/EntityDelta/EntityLeave(1210~)로 대체됐다(N02).

    MapChanged = 1203,

    /// <summary>시야에 새로 들어온 엔티티(N02).</summary>
    EntityEnter = 1210,

    /// <summary>계속 보이는 엔티티 중 바뀐 것(N02). 바뀐 것이 없어도 매 주기 온다.</summary>
    EntityDelta = 1211,

    /// <summary>시야에서 사라진 엔티티(N02).</summary>
    EntityLeave = 1212,

    EquipmentInventoryRequest = 1301,
    EquipmentInventoryResponse = 1302,
    ChangeEquipmentRequest = 1303,
    ChangeEquipmentResponse = 1304,
    AppearanceChanged = 1305,
    AttackNpcRequest = 1401,
    SkillListRequest = 1402,
    SkillListResponse = 1403,
    UseSkillRequest = 1404,
    SkillUsed = 1405,
    PlayerDied = 1406,
    ReviveRequest = 1407,
    PlayerRevived = 1408,
    CharacterProgress = 1409,
    NpcKilled = 1410,
    DiscardItemRequest = 1411,
    DiscardItemResponse = 1412,
}
