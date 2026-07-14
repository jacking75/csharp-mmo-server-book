namespace GatewayServer.Protocol;

public enum ErrorCode : short
{
    None = 0,

    // 게이트웨이 로그인 인증
    InvalidEnterFieldToken = 1001, // EnterFieldToken 검증 실패
    AlreadyLoggedIn        = 1002, // 이미 로그인된 세션
    ServerFull             = 1003, // 최대 접속 수 초과
    DuplicateSession       = 1004, // 같은 세션 중복 등록
    TokenLookupFailed      = 1005, // 토큰 저장소(Redis) 조회 실패
}
