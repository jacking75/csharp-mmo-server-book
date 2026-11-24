using System;
using System.Text;
using System.Security.Cryptography;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SharedProtocol;
using StackExchange.Redis;

namespace GatewayServer.Redis;

public sealed record FieldTicket(long AccountId, long CharacterId, string NickName, int WorldId, int ChannelId, int MapId);
public sealed record TicketConsumeResult(FieldTicket Ticket, string OwnerToken, bool StoreError, bool Accepted);

public sealed class RedisTokenStore
{
    private const string ConsumeScript =
        "local value=redis.call('GET',KEYS[1]); if not value then return {0} end; "
        + "local first=string.find(value,'|'); local second=first and string.find(value,'|',first+1); "
        + "if not second or string.sub(value,1,first-1) ~= ARGV[3] then return {5} end; "
        + "local expected=redis.call('GET',KEYS[2]); if not expected then return {1} end; "
        + "if string.sub(value,first+1,second-1) ~= expected then return {2} end; "
        + "if not redis.call('SET',KEYS[3],ARGV[1],'NX','PX',ARGV[2]) then return {3} end; "
        + "redis.call('DEL',KEYS[1]); return {4,value}";
    private const string RenewScript =
        "if redis.call('GET',KEYS[1]) == ARGV[1] then return redis.call('PEXPIRE',KEYS[1],ARGV[2]) end return 0";
    private const string ReleaseScript = "if redis.call('GET',KEYS[1]) == ARGV[1] then return redis.call('DEL',KEYS[1]) end return 0";
    // 연결은 DI가 소유한다. 운영 명령 구독이 같은 연결을 쓴다.
    private readonly IConnectionMultiplexer _connection;
    private readonly ILogger<RedisTokenStore> _logger;
    private readonly int _leaseMilliseconds;
    private readonly MessageSigner _ticketSigner;

    public RedisTokenStore(IConnectionMultiplexer connection, IOptions<GatewayOptions> options, ILogger<RedisTokenStore> logger)
    {
        _logger = logger;
        _connection = connection;
        _leaseMilliseconds = Math.Clamp(options.Value.AccountLeaseSeconds, 5, 120) * 1000;
        _ticketSigner = new MessageSigner(options.Value.TicketSigningKey);
    }

    /// <summary>Redis 연결이 살아 있는가. readiness가 읽는다.</summary>
    public bool IsConnected => _connection.IsConnected;

    public TicketConsumeResult Consume(long accountId, string ticket)
    {
        try
        {
            var owner = Guid.NewGuid().ToString("N");
            var result = (RedisResult[])_connection.GetDatabase().ScriptEvaluate(ConsumeScript,
                [$"field-ticket:{TokenHash(ticket)}", $"login-generation:{accountId}", $"online-account:{accountId}"],
                [owner, _leaseMilliseconds, accountId]);
            var code = result is { Length: > 0 } ? (long)result[0] : -1;
            if (code != 4 || result.Length != 2)
            {
                return new(null, string.Empty, false, false);
            }

            return TryParseTicket((string)result[1]!, _ticketSigner, out var parsed)
                ? new(parsed, owner, false, true) : new(null, string.Empty, true, false);
        }
        catch (Exception e)
        {
            _logger.LogError(e, "Field ticket consume failed. AccountId={AccountId}", accountId);
            return new(null, string.Empty, true, false);
        }
    }

    public bool Renew(long accountId, string owner)
    {
        try
        {
            return (long)_connection.GetDatabase().ScriptEvaluate(
                RenewScript, [$"online-account:{accountId}"], [owner, _leaseMilliseconds]) == 1;
        }
        catch (Exception e)
        {
            _logger.LogWarning(e, "Account lease renewal failed. AccountId={AccountId}", accountId);
            return false;
        }
    }

    /// <summary>
    /// 접속 중인 캐릭터를 표시한다. TTL을 두는 이유는 Gateway가 죽었을 때 "접속 중"이 영원히 남지 않게 하기 위해서다 —
    /// 살아 있는 Gateway는 lease 갱신 주기마다 이 값을 다시 밀어 넣는다.
    /// </summary>
    public void MarkOnline(int worldId, long accountId, long characterId, string nickName)
    {
        try
        {
            var expiry = TimeSpan.FromMilliseconds(_leaseMilliseconds);
            var database = _connection.GetDatabase();
            database.StringSet(OnlineKeys.Character(worldId, characterId), 1, expiry, flags: CommandFlags.FireAndForget);
            database.StringSet(OnlineKeys.Nickname(worldId, nickName), characterId, expiry, flags: CommandFlags.FireAndForget);

            // 접속 인원을 세는 쪽(대기열)은 TTL 키를 셀 수 없어 정렬 집합을 따로 본다.
            // 점수가 마지막으로 본 시각이라, Gateway 가 죽어도 오래된 점수로 잘려 나간다.
            database.SortedSetAdd(OnlineKeys.WorldOnline(worldId), accountId,
                DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), CommandFlags.FireAndForget);
        }
        catch (RedisException e)
        {
            _logger.LogWarning(e, "Online mark failed. CharacterId={CharacterId}", characterId);
        }
    }

    public void MarkOffline(int worldId, long accountId, long characterId, string nickName)
    {
        try
        {
            var database = _connection.GetDatabase();
            database.KeyDelete(OnlineKeys.Character(worldId, characterId), CommandFlags.FireAndForget);
            database.KeyDelete(OnlineKeys.Nickname(worldId, nickName), CommandFlags.FireAndForget);

            // 나간 자리는 바로 비운다. 기다리지 않으면 대기열이 그만큼 늦게 다음 사람을 들여보낸다.
            database.SortedSetRemove(OnlineKeys.WorldOnline(worldId), accountId, CommandFlags.FireAndForget);
        }
        catch (RedisException e)
        {
            _logger.LogWarning(e, "Online clear failed. CharacterId={CharacterId}", characterId);
        }
    }

    /// <summary>닉네임으로 접속 중인 캐릭터를 찾는다. 없으면 0이다.</summary>
    public long FindOnlineCharacter(int worldId, string nickName)
    {
        if (string.IsNullOrWhiteSpace(nickName))
        {
            return 0;
        }

        try
        {
            var value = _connection.GetDatabase().StringGet(OnlineKeys.Nickname(worldId, nickName));
            return value.HasValue && long.TryParse(value.ToString(), out var characterId) ? characterId : 0;
        }
        catch (RedisException e)
        {
            _logger.LogWarning(e, "Online lookup failed. NickName={NickName}", nickName);
            return 0;
        }
    }

    public void Release(long accountId, string owner)
    {
        try
        {
            _connection.GetDatabase().ScriptEvaluate(ReleaseScript, [$"online-account:{accountId}"], [owner]);
        }
        catch (Exception e)
        {
            _logger.LogWarning(e, "Account lease release failed. AccountId={AccountId}", accountId);
        }
    }

    private static bool TryParseTicket(string value, MessageSigner signer, out FieldTicket ticket)
    {
        ticket = null;
        var parts = value.Split('|');

        // 마지막 조각은 Login이 붙인 서명이다. Redis에 쓸 수 있는 쪽이 만든 티켓은 여기서 걸러진다.
        if (parts.Length != 8 || !signer.Verify(string.Join('|', parts[..7]), parts[7])
            || !long.TryParse(parts[0], out var accountId) || !long.TryParse(parts[2], out var characterId)
            || !int.TryParse(parts[3], out var worldId) || !int.TryParse(parts[4], out var channelId)
            || !int.TryParse(parts[5], out var mapId)
            || accountId <= 0 || characterId <= 0 || worldId <= 0 || channelId <= 0 || mapId <= 0)
        {
            return false;
        }

        try
        {
            var nickName = Encoding.UTF8.GetString(Convert.FromBase64String(parts[6]));
            ticket = new(accountId, characterId, nickName, worldId, channelId, mapId);
            return !string.IsNullOrWhiteSpace(ticket.NickName);
        }
        catch (FormatException)
        {
            return false;
        }
    }

    private static string TokenHash(string ticket)
        => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(ticket))).ToLowerInvariant();
}
