namespace LoginServer.Application.Services;

public enum OpsResult
{
    Ok = 0,
    InvalidRequest = 1,
    NotFound = 2,
    Unavailable = 3,

    /// <summary>지금은 할 수 없다. 캐릭터가 접속 중이라 계정 이관이 거절된 경우다.</summary>
    Busy = 4,

    /// <summary>호출자를 인증하지 못했다. 감사 로그에만 쓰이고 응답은 HTTP 401이다.</summary>
    Unauthorized = 5,

    /// <summary>명령은 실행됐지만 감사 기록을 남기지 못했다. 같은 명령을 다시 보내지 말고 운영 로그에서 확인한다.</summary>
    AuditFailed = 6,
}
