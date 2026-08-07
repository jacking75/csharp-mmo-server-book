using System;
using System.Threading.Tasks;
using LoginServer.Application.Ports;
using LoginServer.Infrastructure.Database;
using CloudStructures;
using CloudStructures.Structures;
using LoginServer.Domain;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using StackExchange.Redis;

namespace LoginServer.Infrastructure.Redis;

public class RedisStore : IRedisStore
{
    private readonly RedisConnection _redisConn;
    private readonly ILogger<RedisStore> _logger;

    public RedisStore(IOptions<DbConfig> dbConfig, ILogger<RedisStore> logger)
    {
        _logger = logger;
        _redisConn = new RedisConnection(new RedisConfig("Redis", dbConfig.Value.Redis));
    }

    public async Task<ErrorCode> SetAccountInfo(Int64 accountId, String token)
    {
        try
        {
            var key = RedisKeyDefs.LoginKey(accountId);
            var redis = new RedisString<UserInfo>(_redisConn, key, TimeSpan.FromDays(ExpiryTimes.AuthTokenDay));
            await redis.SetAsync(new UserInfo { AccountId = accountId, AuthToken = token });
        }
        catch (Exception e)
        {
            _logger.LogError(e, "[RedisStore.SetAccountInfo] AccountId: {AccountId}", accountId);
            return ErrorCode.LoginFailSetAuthToken;
        }

        return ErrorCode.None;
    }

    public async Task<UserInfo> ValidAuthToken(Int64 accountId, String tokenValue)
    {
        try
        {
            var key = RedisKeyDefs.LoginKey(accountId);
            var redis = new RedisString<UserInfo>(_redisConn, key, null);
            var result = await redis.GetAsync();
            return result.Value;
        }
        catch (Exception e)
        {
            _logger.LogError(e, "[RedisStore.ValidAuthToken] AccountId: {AccountId}", accountId);
            return null;
        }
    }

    public async Task<bool> SetNxAsync(String key)
    {
        try
        {
            var redis = new RedisString<String>(_redisConn, key, TimeSpan.FromSeconds(ExpiryTimes.AuthTokenNxSec));
            return await redis.SetAsync("", null, When.NotExists);
        }
        catch (Exception e)
        {
            _logger.LogError(e, "[RedisStore.SetNxAsync] key: {Key}", key);
            return false;
        }
    }

    public async Task<bool> DelNxAsync(String key)
    {
        try
        {
            var redis = new RedisString<String>(_redisConn, key, TimeSpan.FromSeconds(ExpiryTimes.AuthTokenNxSec));
            return await redis.DeleteAsync();
        }
        catch (Exception e)
        {
            _logger.LogError(e, "[RedisStore.DelNxAsync] key: {Key}", key);
            return false;
        }
    }

    public async Task<ErrorCode> SetChangeUserInfo(Int64 accountId, UserInfo userInfo)
    {
        try
        {
            var key = RedisKeyDefs.LoginKey(accountId);
            var redis = new RedisString<UserInfo>(_redisConn, key, TimeSpan.FromDays(ExpiryTimes.AuthTokenDay));
            await redis.SetAsync(userInfo);
        }
        catch (Exception e)
        {
            _logger.LogError(e, "[RedisStore.SetChangeUserInfo] AccountId: {AccountId}", accountId);
            return ErrorCode.LoginFailSetAuthToken;
        }

        return ErrorCode.None;
    }
}
