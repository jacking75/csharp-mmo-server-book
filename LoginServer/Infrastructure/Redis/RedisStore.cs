using System;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using LoginServer.Application.Ports;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using SharedProtocol;
using StackExchange.Redis;

namespace LoginServer.Infrastructure.Redis;

// 로그인 세션·요청 자물쇠·로그인 실패 잠금은 책임별 partial 파일에 있다. 이 파일에는 공통 상태와 입장 대기열을 둔다.
public sealed partial class RedisStore : IRedisStore
{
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
        _logger = logger;
        _connection = connection;
        _ticketSigner = new MessageSigner(configuration["Security:TicketSigningKey"] ?? string.Empty);

        var lifetimeMinutes = configuration.GetValue("Login:TokenLifetimeMinutes", ExpiryTimes.DefaultAuthTokenMinutes);
        if (lifetimeMinutes is < ExpiryTimes.MinAuthTokenMinutes or > ExpiryTimes.MaxAuthTokenMinutes)
        {
            throw new InvalidOperationException(
                $"Login:TokenLifetimeMinutes must be {ExpiryTimes.MinAuthTokenMinutes}-{ExpiryTimes.MaxAuthTokenMinutes}.");
        }

        _tokenLifetime = TimeSpan.FromMinutes(lifetimeMinutes);
    }

    /// <summary>Redis 연결이 살아 있는가. readiness가 읽는다.</summary>
    public bool IsConnected => _connection.IsConnected;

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
        if (capacity <= 0)
        {
            return new QueueAdmission(true, 0);
        }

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

    private static bool HashMatches(string storedHash, string token)
        => storedHash is not null
            && CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(storedHash), Encoding.UTF8.GetBytes(TokenHash(token)));

    private static string TokenHash(string ticket)
        => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(ticket))).ToLowerInvariant();
}
