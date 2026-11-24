using System;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using StackExchange.Redis;

namespace LoginServer.Infrastructure.Redis;

// 계정 단위 HTTP 요청 자물쇠와 대기열 SSE 스트림 자리.
public sealed partial class RedisStore
{
    private const string ReleaseIfOwnerScript =
        "if redis.call('GET', KEYS[1]) == ARGV[1] then "
        + "return redis.call('DEL', KEYS[1]) end return 0";

    private const string RenewIfOwnerScript =
        "if redis.call('GET', KEYS[1]) == ARGV[1] then "
        + "return redis.call('EXPIRE', KEYS[1], ARGV[2]) end return 0";

    private const int QueueStreamLeaseSeconds = 20;

    public async Task<bool> TryAcquireRequestLockAsync(long accountId, string owner)
    {
        try
        {
            return await _connection.GetDatabase().StringSetAsync(
                RedisKeyDefs.HttpRequest(accountId), owner, TimeSpan.FromSeconds(ExpiryTimes.AuthTokenNxSec), When.NotExists);
        }
        catch (Exception e)
        {
            _logger.LogError(e, "HTTP request lock acquire failed. AccountId={AccountId}", accountId);
            return false;
        }
    }

    public async Task ReleaseRequestLockAsync(long accountId, string owner)
    {
        try
        {
            await _connection.GetDatabase().ScriptEvaluateAsync(ReleaseIfOwnerScript, [RedisKeyDefs.HttpRequest(accountId)], [owner]);
        }
        catch (Exception e)
        {
            _logger.LogWarning(e, "HTTP request lock release failed. AccountId={AccountId}", accountId);
        }
    }

    public async Task<bool> TryAcquireQueueStreamAsync(long accountId, string owner)
    {
        try
        {
            return await _connection.GetDatabase().StringSetAsync(
                RedisKeyDefs.QueueStream(accountId), owner, TimeSpan.FromSeconds(QueueStreamLeaseSeconds), When.NotExists);
        }
        catch (Exception exception)
        {
            _logger.LogWarning(exception, "Queue stream acquire failed. AccountId={AccountId}", accountId);
            return false;
        }
    }

    public async Task<bool> RenewQueueStreamAsync(long accountId, string owner)
    {
        try
        {
            var renewed = await _connection.GetDatabase().ScriptEvaluateAsync(
                RenewIfOwnerScript, [RedisKeyDefs.QueueStream(accountId)], [owner, QueueStreamLeaseSeconds]);
            return (long)renewed == 1;
        }
        catch (Exception exception)
        {
            _logger.LogWarning(exception, "Queue stream renew failed. AccountId={AccountId}", accountId);
            return false;
        }
    }

    public async Task ReleaseQueueStreamAsync(long accountId, string owner)
    {
        try
        {
            await _connection.GetDatabase().ScriptEvaluateAsync(ReleaseIfOwnerScript, [RedisKeyDefs.QueueStream(accountId)], [owner]);
        }
        catch (Exception exception)
        {
            _logger.LogWarning(exception, "Queue stream release failed. AccountId={AccountId}", accountId);
        }
    }
}
