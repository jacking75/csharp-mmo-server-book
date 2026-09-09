using System;
using System.Text.Json;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using LoginServer.Application.Ports;
using LoginServer.Domain;
using LoginServer.Infrastructure.Database;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using StackExchange.Redis;

namespace LoginServer.Infrastructure.Redis;

public sealed class RedisStore : IRedisStore, IDisposable
{
    private const string SetLoginScript = "local session=cjson.decode(ARGV[1]); session.LoginGeneration=ARGV[2]; redis.call('SET', KEYS[1], cjson.encode(session), 'EX', ARGV[3]); redis.call('SET', KEYS[2], ARGV[2], 'EX', ARGV[3]); return 1";
    private const string IssueTicketScript = "if redis.call('EXISTS', KEYS[3]) == 1 then return 0 end; redis.call('SET', KEYS[2], ARGV[1], 'EX', ARGV[2]); return 1";
    private const string ReleaseIfOwnerScript = "if redis.call('GET', KEYS[1]) == ARGV[1] then return redis.call('DEL', KEYS[1]) end return 0";
    private readonly ConnectionMultiplexer _connection;
    private readonly ILogger<RedisStore> _logger;

    public RedisStore(IOptions<DbConfig> config, ILogger<RedisStore> logger)
    { _logger = logger; _connection = ConnectionMultiplexer.Connect(config.Value.Redis); }

    /// <summary>Redis 연결이 살아 있는가. readiness(M03)가 읽는다.</summary>
    public bool IsConnected => _connection.IsConnected;

    public async Task<ErrorCode> SetAccountInfo(long accountId, string token)
    {
        try
        {
            var user = new UserInfo { AccountId = accountId, AuthToken = token };
            var generation = Guid.NewGuid().ToString("N");
            user.LoginGeneration = generation;
            await _connection.GetDatabase().ScriptEvaluateAsync(SetLoginScript,
                [RedisKeyDefs.LoginKey(accountId), RedisKeyDefs.LoginGeneration(accountId)],
                [JsonSerializer.Serialize(user), generation, ExpiryTimes.AuthTokenDay * 86400]);
            return ErrorCode.None;
        }
        catch (Exception e) { _logger.LogError(e, "Login session save failed. AccountId={AccountId}", accountId); return ErrorCode.LoginFailSetAuthToken; }
    }

    public async Task<UserInfo> ValidAuthToken(long accountId, string token)
    {
        try { var value = await _connection.GetDatabase().StringGetAsync(RedisKeyDefs.LoginKey(accountId)); return value.HasValue ? JsonSerializer.Deserialize<UserInfo>(value.ToString()) : null; }
        catch (Exception e) { _logger.LogError(e, "Login session lookup failed. AccountId={AccountId}", accountId); return null; }
    }

    public async Task<ErrorCode> IssueFieldTicketAsync(UserInfo user, string ticket)
    {
        try
        {
            var payload = string.Join('|', user.AccountId, user.LoginGeneration, user.CharacterId, user.WorldId, user.FieldChannelNum, user.MapId,
                Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(user.NickName)));
            var result = await _connection.GetDatabase().ScriptEvaluateAsync(IssueTicketScript,
                [RedisKeyDefs.LoginGeneration(user.AccountId), RedisKeyDefs.FieldTicket(TokenHash(ticket)), RedisKeyDefs.OnlineAccount(user.AccountId)],
                [payload, ExpiryTimes.FieldTicketSeconds]);
            return (long)result == 1 ? ErrorCode.None : ErrorCode.DuplicatedLogin;
        }
        catch (Exception e) { _logger.LogError(e, "Field ticket issuance failed. AccountId={AccountId}", user.AccountId); return ErrorCode.LoginFailSetAuthToken; }
    }

    public async Task<bool> TryAcquireRequestLockAsync(long accountId, string owner)
    {
        try { return await _connection.GetDatabase().StringSetAsync(RedisKeyDefs.HttpRequest(accountId), owner, TimeSpan.FromSeconds(ExpiryTimes.AuthTokenNxSec), When.NotExists); }
        catch (Exception e) { _logger.LogError(e, "HTTP request lock acquire failed. AccountId={AccountId}", accountId); return false; }
    }

    public async Task ReleaseRequestLockAsync(long accountId, string owner)
    {
        try { await _connection.GetDatabase().ScriptEvaluateAsync(ReleaseIfOwnerScript, [RedisKeyDefs.HttpRequest(accountId)], [owner]); }
        catch (Exception e) { _logger.LogWarning(e, "HTTP request lock release failed. AccountId={AccountId}", accountId); }
    }

    public async Task<ErrorCode> SetChangeUserInfo(long accountId, UserInfo user)
    {
        try { await _connection.GetDatabase().StringSetAsync(RedisKeyDefs.LoginKey(accountId), JsonSerializer.Serialize(user), TimeSpan.FromDays(ExpiryTimes.AuthTokenDay)); return ErrorCode.None; }
        catch (Exception e) { _logger.LogError(e, "Login session update failed. AccountId={AccountId}", accountId); return ErrorCode.LoginFailSetAuthToken; }
    }

    public void Dispose() => _connection.Dispose();

    private static string TokenHash(string ticket) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(ticket))).ToLowerInvariant();
}
