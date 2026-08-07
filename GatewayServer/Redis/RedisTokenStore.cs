using System;

using CloudStructures;
using CloudStructures.Structures;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace GatewayServer.Redis;

// 로그인 서버가 EnterField 시 Redis에 저장한 UserInfo를 조회한다.
// RedisProcessor 스레드에서만 호출되며, 그 스레드에서 블로킹으로 동작한다.
public sealed class RedisTokenStore
{
    private readonly RedisConnection _redis;
    private readonly ILogger<RedisTokenStore> _logger;

    public RedisTokenStore(IOptions<GatewayOptions> options, ILogger<RedisTokenStore> logger)
    {
        _logger = logger;
        _redis = new RedisConnection(new RedisConfig("Gateway", options.Value.Redis));
    }

    // 조회에 성공하면 true(키가 없으면 userInfo는 null). Redis 오류로 조회 자체가 실패하면 false.
    // 인프라 장애를 "토큰 없음"과 구분해 클라이언트에 다른 결과를 돌려주기 위함이다.
    public bool TryFindUser(long accountId, out UserInfo userInfo)
    {
        userInfo = null;
        try
        {
            var key = RedisKeys.Login(accountId);
            var entry = new RedisString<UserInfo>(_redis, key, null);

            // CloudStructures는 비동기 API만 제공하므로 Redis 전용 스레드에서 블로킹으로 대기한다.
            var result = entry.GetAsync().GetAwaiter().GetResult();
            userInfo = result.HasValue ? result.Value : null;
            return true;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "토큰 조회 실패 Account={AccountId}", accountId);
            return false;
        }
    }
}
