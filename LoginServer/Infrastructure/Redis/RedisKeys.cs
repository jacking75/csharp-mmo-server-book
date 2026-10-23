using System;

namespace LoginServer.Infrastructure.Redis;

// 주의: Redis 키 포맷과 TTL은 같은 Redis를 공유하는 다른 서버와 반드시 일치해야 한다.
//       값을 바꾸면 다른 서버가 토큰을 찾지 못한다.

public static class RedisKeyDefs
{
    public static String LoginKey(Int64 accountId) => $"login:{accountId}";
    public static String LoginGeneration(Int64 accountId) => $"login-generation:{accountId}";
    public static String FieldTicket(String tokenHash) => $"field-ticket:{tokenHash}";
    public static String OnlineAccount(Int64 accountId) => $"online-account:{accountId}";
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
    public const Int32 AccountLeaseSeconds = 20;

    /// <summary>로그인 실패를 세는 창(초). 이 시간이 지나면 실패 횟수는 잊는다.</summary>
    public const Int32 LoginFailureWindowSeconds = 300;

    /// <summary>잠금이 풀릴 때까지의 시간(초).</summary>
    public const Int32 LoginLockSeconds = 300;
}
