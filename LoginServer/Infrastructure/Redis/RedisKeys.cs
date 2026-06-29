using System;

namespace LoginServer.Infrastructure.Redis;

// 주의: Redis 키 포맷과 TTL은 같은 Redis를 공유하는 다른 서버와 반드시 일치해야 한다.
//       값을 바꾸면 다른 서버가 토큰을 찾지 못한다.

public static class RedisKeyDefs
{
    public static String LoginKey(Int64 accountId) => $"login:{accountId}";
}

public static class ExpiryTimes
{
    public const Int32 AuthTokenDay = 1;
    public const Int32 AuthTokenNxSec = 30;
}
