using System;
using System.Text.Json;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using LoginServer.Application.Ports;
using LoginServer.Domain;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using SharedProtocol;
using StackExchange.Redis;

namespace LoginServer.Infrastructure.Redis;

public sealed class RedisStore : IRedisStore
{
    private const string SetLoginScript = "local session=cjson.decode(ARGV[1]); session.LoginGeneration=ARGV[2]; redis.call('SET', KEYS[1], cjson.encode(session), 'EX', ARGV[3]); redis.call('SET', KEYS[2], ARGV[2], 'EX', ARGV[3]); return 1";
    private const string IssueTicketScript = "if redis.call('EXISTS', KEYS[3]) == 1 then return 0 end; redis.call('SET', KEYS[2], ARGV[1], 'EX', ARGV[2]); return 1";
    private const string ReleaseIfOwnerScript = "if redis.call('GET', KEYS[1]) == ARGV[1] then return redis.call('DEL', KEYS[1]) end return 0";
    private const string RenewIfOwnerScript = "if redis.call('GET', KEYS[1]) == ARGV[1] then return redis.call('EXPIRE', KEYS[1], ARGV[2]) end return 0";
    private const int QueueStreamLeaseSeconds = 20;
    // 연결은 DI가 소유한다. 운영 도구의 점검 상태·명령 방송이 같은 연결을 쓴다.
    private readonly IConnectionMultiplexer _connection;
    private readonly ILogger<RedisStore> _logger;

    // 로그인 토큰이 Redis에 머무는 시간. 설정으로 정하되 범위를 벗어나면 기동을 거부한다 —
    // 0이나 음수는 곧바로 만료되거나 EXPIRE 오류가 되고, 너무 길면 탈취한 토큰의 수명이 늘어난다.
    private readonly TimeSpan _tokenLifetime;

    // 티켓 본문에 서명을 붙여 Redis에 쓴다. Gateway만 같은 키로 확인하므로 Redis에 쓸 수 있는 쪽이 티켓을 만들어 넣지 못한다.
    private readonly MessageSigner _ticketSigner;

    public RedisStore(IConnectionMultiplexer connection, ILogger<RedisStore> logger, IConfiguration configuration)
    {
        _logger = logger; _connection = connection;
        _ticketSigner = new MessageSigner(configuration["Security:TicketSigningKey"] ?? string.Empty);
        var lifetimeMinutes = configuration.GetValue("Login:TokenLifetimeMinutes", ExpiryTimes.DefaultAuthTokenMinutes);
        if (lifetimeMinutes is < ExpiryTimes.MinAuthTokenMinutes or > ExpiryTimes.MaxAuthTokenMinutes)
            throw new InvalidOperationException($"Login:TokenLifetimeMinutes must be {ExpiryTimes.MinAuthTokenMinutes}-{ExpiryTimes.MaxAuthTokenMinutes}.");
        _tokenLifetime = TimeSpan.FromMinutes(lifetimeMinutes);
    }

    /// <summary>Redis 연결이 살아 있는가. readiness가 읽는다.</summary>
    public bool IsConnected => _connection.IsConnected;

    public async Task<ErrorCode> SetAccountInfo(long accountId, string token)
    {
        try
        {
            // Redis에는 토큰 원문이 아니라 해시만 둔다. Redis를 읽을 수 있는 쪽이 남의 토큰으로 로그인하지 못하게 한다.
            var user = new UserInfo { AccountId = accountId, AuthToken = TokenHash(token) };
            var generation = Guid.NewGuid().ToString("N");
            user.LoginGeneration = generation;
            await _connection.GetDatabase().ScriptEvaluateAsync(SetLoginScript,
                [RedisKeyDefs.LoginKey(accountId), RedisKeyDefs.LoginGeneration(accountId)],
                [JsonSerializer.Serialize(user), generation, (long)_tokenLifetime.TotalSeconds]);
            return ErrorCode.None;
        }
        catch (Exception e) { _logger.LogError(e, "Login session save failed. AccountId={AccountId}", accountId); return ErrorCode.LoginFailSetAuthToken; }
    }

    /// <summary>
    /// 로그아웃. 세션과 세대 키를 함께 지운다. 세대 키가 사라지면 이미 발급된 티켓의 세대도 더는 맞지 않는다.
    /// 지우지 못하면 토큰이 살아 있으므로 실패를 호출자에게 알린다.
    /// </summary>
    public async Task<ErrorCode> RevokeAccountInfo(long accountId)
    {
        try
        {
            await _connection.GetDatabase().KeyDeleteAsync([RedisKeyDefs.LoginKey(accountId), RedisKeyDefs.LoginGeneration(accountId)]);
            return ErrorCode.None;
        }
        catch (Exception e) { _logger.LogError(e, "Login session revoke failed. AccountId={AccountId}", accountId); return ErrorCode.LogoutFailException; }
    }

    public async Task<UserInfo> ValidAuthToken(long accountId, string token)
    {
        try
        {
            var value = await _connection.GetDatabase().StringGetAsync(RedisKeyDefs.LoginKey(accountId));
            if (!value.HasValue) return null;
            var user = JsonSerializer.Deserialize<UserInfo>(value.ToString());
            // 저장된 값은 해시다. 객체에는 해시를 그대로 두어야 이후 SetChangeUserInfo 가 원문을 다시 쓰지 않는다.
            return user is not null && !string.IsNullOrEmpty(token) && HashMatches(user.AuthToken, token) ? user : null;
        }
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
                [payload + "|" + _ticketSigner.Sign(payload), ExpiryTimes.FieldTicketSeconds]);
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

    public async Task<bool> TryAcquireQueueStreamAsync(long accountId, string owner)
    {
        try { return await _connection.GetDatabase().StringSetAsync(RedisKeyDefs.QueueStream(accountId), owner, TimeSpan.FromSeconds(QueueStreamLeaseSeconds), When.NotExists); }
        catch (Exception exception) { _logger.LogWarning(exception, "Queue stream acquire failed. AccountId={AccountId}", accountId); return false; }
    }

    public async Task<bool> RenewQueueStreamAsync(long accountId, string owner)
    {
        try { return (long)await _connection.GetDatabase().ScriptEvaluateAsync(RenewIfOwnerScript, [RedisKeyDefs.QueueStream(accountId)], [owner, QueueStreamLeaseSeconds]) == 1; }
        catch (Exception exception) { _logger.LogWarning(exception, "Queue stream renew failed. AccountId={AccountId}", accountId); return false; }
    }

    public async Task ReleaseQueueStreamAsync(long accountId, string owner)
    {
        try { await _connection.GetDatabase().ScriptEvaluateAsync(ReleaseIfOwnerScript, [RedisKeyDefs.QueueStream(accountId)], [owner]); }
        catch (Exception exception) { _logger.LogWarning(exception, "Queue stream release failed. AccountId={AccountId}", accountId); }
    }

    public async Task<ErrorCode> SetChangeUserInfo(long accountId, UserInfo user)
    {
        try { await _connection.GetDatabase().StringSetAsync(RedisKeyDefs.LoginKey(accountId), JsonSerializer.Serialize(user), _tokenLifetime); return ErrorCode.None; }
        catch (Exception e) { _logger.LogError(e, "Login session update failed. AccountId={AccountId}", accountId); return ErrorCode.LoginFailSetAuthToken; }
    }

    // ---- 로그인 실패 잠금 -----------------------------------------------------------
    //
    // 비밀번호를 PBKDF2로 바꿔도 흔한 비밀번호를 계속 찔러 보는 것은 막지 못한다. 계정마다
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
            _logger.LogWarning("Account login locked after repeated failures. Email={Email}", LogMask.Fingerprint(email));
            return true;
        }
        catch (Exception e) { _logger.LogWarning(e, "Login failure record failed."); return false; }
    }

    public async Task ClearLoginFailuresAsync(string email)
    {
        try { await _connection.GetDatabase().KeyDeleteAsync(RedisKeyDefs.LoginFailures(email)); }
        catch (Exception e) { _logger.LogWarning(e, "Login failure reset failed."); }
    }

    /// <summary>
    /// 대기열 판정. 세 가지를 <b>한 번의 왕복 안에서</b> 한다 — 죽은 항목 청소, 정원 확인, 줄 세우기.
    ///
    /// Lua 로 묶는 이유는 로그인 서버가 여러 대이기 때문이다. 나눠서 하면 두 대가 같은 빈자리를
    /// 각자 발견해 정원을 넘겨 들여보낸다.
    ///
    /// 자리가 나면 그 계정을 <b>접속 집합에 미리 넣는다</b>. 티켓을 받고 Gateway 에 붙기까지 몇 초가
    /// 걸리는데, 그 사이를 빈자리로 세면 정원의 몇 배가 한꺼번에 통과한다. 붙지 않으면 오래된 점수로
    /// 잘려 나가므로 자리는 저절로 돌아온다.
    /// </summary>
    private const string AdmitScript = @"
local now = tonumber(ARGV[1])
local capacity = tonumber(ARGV[2])
local account = ARGV[3]
local stale = now - tonumber(ARGV[4])
redis.call('ZREMRANGEBYSCORE', KEYS[1], '-inf', stale)
local dead = redis.call('ZRANGEBYSCORE', KEYS[3], '-inf', stale)
for i = 1, #dead do
  redis.call('ZREM', KEYS[2], dead[i])
  redis.call('ZREM', KEYS[3], dead[i])
end
local function admit()
  redis.call('ZREM', KEYS[2], account)
  redis.call('ZREM', KEYS[3], account)
  redis.call('ZADD', KEYS[1], now, account)
  return {1, 0}
end
if redis.call('ZSCORE', KEYS[1], account) then return admit() end
local online = redis.call('ZCARD', KEYS[1])
local waiting = redis.call('ZCARD', KEYS[2])
if online < capacity and waiting == 0 then return admit() end
if not redis.call('ZSCORE', KEYS[2], account) then redis.call('ZADD', KEYS[2], now, account) end
redis.call('ZADD', KEYS[3], now, account)
local rank = redis.call('ZRANK', KEYS[2], account)
if rank < capacity - online then return admit() end
return {0, rank + 1}";

    /// <summary>줄에 선 사람이 이 시간 동안 다시 묻지 않으면 포기한 것으로 본다.</summary>
    private const int QueueHeartbeatSeconds = 30;

    public async Task<QueueAdmission> TryAdmitAsync(int worldId, long accountId, int capacity)
    {
        // 정원을 두지 않은 월드는 줄을 세우지 않는다. 판정 자체가 없으므로 왕복도 없다.
        if (capacity <= 0) return new QueueAdmission(true, 0);
        try
        {
            var result = (RedisResult[])await _connection.GetDatabase().ScriptEvaluateAsync(AdmitScript,
                [OnlineKeys.WorldOnline(worldId), $"login-queue:{worldId}", $"login-queue-alive:{worldId}"],
                [DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), capacity, accountId, QueueHeartbeatSeconds * 1000]);
            return result is { Length: 2 } && (long)result[0] == 1
                ? new QueueAdmission(true, 0)
                : new QueueAdmission(false, (int)(long)result![1]);
        }
        catch (Exception e)
        {
            // Redis 장애로 정원을 셀 수 없다. 여기서 전원을 막으면 장애가 서비스 정지로 번지므로 통과시킨다.
            _logger.LogError(e, "Login queue admission failed. World={WorldId}", worldId);
            return new QueueAdmission(true, 0);
        }
    }

    /// <summary>이 횟수만큼 연속으로 틀리면 잠근다.</summary>
    private const int LoginFailureLimit = 10;

    private static bool HashMatches(string storedHash, string token)
        => storedHash is not null && CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(storedHash), Encoding.UTF8.GetBytes(TokenHash(token)));

    private static string TokenHash(string ticket) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(ticket))).ToLowerInvariant();
}
