using System;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using SharedProtocol;

namespace LoginServer.Infrastructure.Redis;

// ---- 로그인 실패 잠금 -----------------------------------------------------------
//
// 비밀번호를 PBKDF2로 바꿔도 흔한 비밀번호를 계속 찔러 보는 것은 막지 못한다. 계정마다
// 실패 횟수를 세고 기준을 넘기면 잠근다. Redis에 두는 이유는 LoginServer가 여러 대여도
// 같은 계정의 실패가 합산돼야 하기 때문이다 — 프로세스 안에 두면 서버 수만큼 시도가 늘어난다.
//
// Redis 장애 시에는 잠그지 않고 통과시킨다. 잠금은 방어 장치이고, 그것 때문에 정상 사용자가
// 전부 로그인하지 못하는 쪽이 더 큰 사고다.
public sealed partial class RedisStore
{
    /// <summary>이 횟수만큼 연속으로 틀리면 잠근다.</summary>
    private const int LoginFailureLimit = 10;

    public async Task<bool> IsLoginLockedAsync(string email)
    {
        try
        {
            return await _connection.GetDatabase().KeyExistsAsync(RedisKeyDefs.LoginLock(email));
        }
        catch (Exception e)
        {
            _logger.LogWarning(e, "Login lock lookup failed.");
            return false;
        }
    }

    public async Task<bool> RecordLoginFailureAsync(string email)
    {
        try
        {
            var database = _connection.GetDatabase();
            var failures = await database.StringIncrementAsync(RedisKeyDefs.LoginFailures(email));
            if (failures == 1)
            {
                await database.KeyExpireAsync(
                    RedisKeyDefs.LoginFailures(email), TimeSpan.FromSeconds(ExpiryTimes.LoginFailureWindowSeconds));
            }

            if (failures < LoginFailureLimit)
            {
                return false;
            }

            await database.StringSetAsync(RedisKeyDefs.LoginLock(email), failures, TimeSpan.FromSeconds(ExpiryTimes.LoginLockSeconds));
            await database.KeyDeleteAsync(RedisKeyDefs.LoginFailures(email));
            _logger.LogWarning("Account login locked after repeated failures. Email={Email}", LogMask.Fingerprint(email));
            return true;
        }
        catch (Exception e)
        {
            _logger.LogWarning(e, "Login failure record failed.");
            return false;
        }
    }

    public async Task ClearLoginFailuresAsync(string email)
    {
        try
        {
            await _connection.GetDatabase().KeyDeleteAsync(RedisKeyDefs.LoginFailures(email));
        }
        catch (Exception e)
        {
            _logger.LogWarning(e, "Login failure reset failed.");
        }
    }
}
