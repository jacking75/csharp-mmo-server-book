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
    /// <summary>
    /// 클라이언트 구간 암호화의 손교환(P01). 이 둘만 평문으로 오간다 —
    /// 손교환이 끝난 뒤의 모든 프레임은 <see cref="SecureFrame"/> 안에 들어간다.
    /// </summary>
    SecureHandshakeRequest = 1000,
    SecureHandshakeResponse = 1001,

    LoginRequest = 1002,
    LoginResponse = 1003,
    ForceClose = 1005,

    /// <summary>끊긴 세션을 이어 붙인다. 로그인부터 다시 하지 않는다(N05).</summary>
    ResumeRequest = 1006,
    ResumeResponse = 1007,

    FieldEnterResponse = 1101,
    LeaveFieldRequest = 1102,
    LeaveFieldResponse = 1103,

    /// <summary>게임 안에서 채널을 바꾼다(P14). 맵은 그대로고 사본만 옮긴다.</summary>
    ChannelChangeRequest = 1104,
    ChannelChangeResponse = 1105,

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

    /// <summary>운영 공지(O05). 서버가 먼저 보낸다. 모르는 클라이언트는 무시하면 된다.</summary>
    ServerNotice = 1501,

    // 1600번대: 채팅(C01). 1700번대: 파티(C02). 1800번대: 친구·길드(C03).
    // 1900번대: 상점·우편·거래(C04). 2200번대: 퀘스트(C05). 2300번대: 랭킹(C06).
    // 2000번대는 Gateway<->Field 링크(InternalFieldPacketId)가 쓰므로 클라이언트 패킷에 쓰지 않는다.
    ChatRequest = 1601,
    ChatMessage = 1602,

    PartyCommandRequest = 1701,
    PartyStateNotice = 1702,
    PartyInviteNotice = 1703,

    SocialCommandRequest = 1801,
    SocialStateResponse = 1802,

    ShopCommandRequest = 1901,
    ShopCommandResponse = 1902,
    MailListRequest = 1903,
    MailListResponse = 1904,
    MailClaimRequest = 1905,
    MailClaimResponse = 1906,
    TradeCommandRequest = 1910,
    TradeStateNotice = 1911,

    QuestCommandRequest = 2201,
    QuestListResponse = 2202,
    QuestCommandResponse = 2203,

    RankingRequest = 2301,
    RankingResponse = 2302,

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

    /// <summary>
    /// 봉인된 프레임(P01). 바디는 안쪽 프레임 전체의 암호문 + 인증 태그다.
    /// 다른 번호와 달리 이것은 <b>겉봉</b>이라 처리기가 없다 — 받는 즉시 풀어 안쪽 번호로 다시 태운다.
    /// </summary>
    SecureFrame = 1999,
}
