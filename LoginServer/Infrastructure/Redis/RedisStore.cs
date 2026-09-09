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

    // ---- 로그인 실패 잠금 (S03) -----------------------------------------------------------
    //
    // 비밀번호를 PBKDF2로 바꿔도(S01) 흔한 비밀번호를 계속 찔러 보는 것은 막지 못한다. 계정마다
    // 실패 횟수를 세고 기준을 넘기면 잠근다. Redis에 두는 이유는 LoginServer가 여러 대여도
    // 같은 계정의 실패가 합산돼야 하기 때문이다 — 프로세스 안에 두면 서버 수만큼 시도가 늘어난다.
    //
    // Redis 장애 시에는 잠그지 않고 통과시킨다. 잠금은 방어 장치이고, 그것 때문에 정상 사용자가
    // 전부 로그인하지 못하는 쪽이 더 큰 사고다.

    public async Task<bool> IsLoginLockedAsync(string email)
    {
        try { return await _connection.GetDatabase().KeyExistsAsync(RedisKeyDefs.LoginLock(email)); }
        catch (Exception e) { _logger.LogWarning(e, "Login lock lookup failed."); return false; }
    }

    public async Task<bool> RecordLoginFailureAsync(string email)
    {
        try
        {
            var database = _connection.GetDatabase();
            var failures = await database.StringIncrementAsync(RedisKeyDefs.LoginFailures(email));
            if (failures == 1) await database.KeyExpireAsync(RedisKeyDefs.LoginFailures(email), TimeSpan.FromSeconds(ExpiryTimes.LoginFailureWindowSeconds));
            if (failures < LoginFailureLimit) return false;
            await database.StringSetAsync(RedisKeyDefs.LoginLock(email), failures, TimeSpan.FromSeconds(ExpiryTimes.LoginLockSeconds));
            await database.KeyDeleteAsync(RedisKeyDefs.LoginFailures(email));
            _logger.LogWarning("Account login locked after repeated failures. Email={Email}", email);
            return true;
        }
        catch (Exception e) { _logger.LogWarning(e, "Login failure record failed."); return false; }
    }

    public async Task ClearLoginFailuresAsync(string email)
    {
        try { await _connection.GetDatabase().KeyDeleteAsync(RedisKeyDefs.LoginFailures(email)); }
        catch (Exception e) { _logger.LogWarning(e, "Login failure reset failed."); }
    }

    /// <summary>이 횟수만큼 연속으로 틀리면 잠근다.</summary>
    private const int LoginFailureLimit = 10;

    public void Dispose() => _connection.Dispose();

    private static string TokenHash(string ticket) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(ticket))).ToLowerInvariant();
}
