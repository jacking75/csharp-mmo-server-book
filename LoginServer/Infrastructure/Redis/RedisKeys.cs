using System;

namespace LoginServer.Infrastructure.Redis;

// LoginServer 만 쓰는 키다. Gateway 와 함께 쓰는 키는 SharedProtocol.AccountKeys 에 있다.

public static class RedisKeyDefs
{
    public static String LoginKey(Int64 accountId) => $"login:{accountId}";
    public static String HttpRequest(Int64 accountId) => $"http-request:{accountId}";
    public static String QueueStream(Int64 accountId) => $"login-queue-stream:{accountId}";
    public static String LoginFailures(String email) => $"login-failures:{email}";
    public static String LoginLock(String email) => $"login-lock:{email}";
}

public static class ExpiryTimes
{
    /// <summary>로그인 토큰 수명의 기본값(분). 설정 <c>Login:TokenLifetimeMinutes</c>로 바꾼다.</summary>
    public const Int32 DefaultAuthTokenMinutes = 24 * 60;
    public const Int32 MinAuthTokenMinutes = 5;
    public const Int32 MaxAuthTokenMinutes = 7 * 24 * 60;
    public const Int32 AuthTokenNxSec = 30;
    public const Int32 FieldTicketSeconds = 30;

    /// <summary>로그인 실패를 세는 창(초). 이 시간이 지나면 실패 횟수는 잊는다.</summary>
    public const Int32 LoginFailureWindowSeconds = 300;

    /// <summary>잠금이 풀릴 때까지의 시간(초).</summary>
    public const Int32 LoginLockSeconds = 300;
}
