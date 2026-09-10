namespace GatewayServer.Protocol;

public enum GatewayErrorCode : short
{
    None = 0,
    InvalidEnterFieldToken = 1001,
    AlreadyLoggedIn = 1002,
    ServerFull = 1003,
    DuplicateSession = 1004,
    TokenLookupFailed = 1005,
    AccountAlreadyConnected = 1006,
    WorldMismatch = 1007,

    /// <summary>클라이언트의 프로토콜 버전이 서버와 다르다. 클라이언트를 갱신해야 한다(S04).</summary>
    ProtocolVersionMismatch = 1008,

    /// <summary>재개 토큰이 없거나 만료됐다. 로그인부터 다시 해야 한다(N05).</summary>
    ResumeRejected = 1009,

    /// <summary>서버가 정상 종료 중이다. 클라이언트는 재접속을 안내한다(O01).</summary>
    ServerShuttingDown = 1010,

    /// <summary>운영자가 접속을 끊었다(O05).</summary>
    KickedByOperator = 1011,

    /// <summary>
    /// 이 Gateway 가 내려가면서 입장을 다른 Gateway 에게 넘겼다(P03).
    /// 클라이언트는 로그인부터 다시 하지 말고 재개 토큰으로 곧바로 다시 붙어야 한다.
    /// </summary>
    GatewayHandover = 1012,
    FieldUnavailable = 1101,
    FieldEntryRejected = 1102,
    FieldEntryTimeout = 1103,
    FieldLeaseLost = 1104,
}
