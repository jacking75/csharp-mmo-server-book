using System;
using System.Text;
using System.Security.Cryptography;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using StackExchange.Redis;

namespace GatewayServer.Redis;

public sealed record FieldTicket(long AccountId, long CharacterId, string NickName, int WorldId, int ChannelId, int MapId);
public sealed record TicketConsumeResult(FieldTicket Ticket, string OwnerToken, bool StoreError, bool Accepted);

public sealed class RedisTokenStore : IDisposable
{
    private const string ConsumeScript = "local value=redis.call('GET',KEYS[1]); if not value then return {0} end; local first=string.find(value,'|'); local second=first and string.find(value,'|',first+1); if not second or string.sub(value,1,first-1) ~= ARGV[3] then return {5} end; local expected=redis.call('GET',KEYS[2]); if not expected then return {1} end; if string.sub(value,first+1,second-1) ~= expected then return {2} end; if not redis.call('SET',KEYS[3],ARGV[1],'NX','PX',ARGV[2]) then return {3} end; redis.call('DEL',KEYS[1]); return {4,value}";
    private const string RenewScript = "if redis.call('GET',KEYS[1]) == ARGV[1] then return redis.call('PEXPIRE',KEYS[1],ARGV[2]) end return 0";
    private const string ReleaseScript = "if redis.call('GET',KEYS[1]) == ARGV[1] then return redis.call('DEL',KEYS[1]) end return 0";
    private readonly ConnectionMultiplexer _connection;
    private readonly ILogger<RedisTokenStore> _logger;
    private readonly int _leaseMilliseconds;

    public RedisTokenStore(IOptions<GatewayOptions> options, ILogger<RedisTokenStore> logger)
    {
        _logger = logger;
        _connection = ConnectionMultiplexer.Connect(options.Value.Redis);
        _leaseMilliseconds = Math.Clamp(options.Value.AccountLeaseSeconds, 5, 120) * 1000;
    }

    /// <summary>Redis 연결이 살아 있는가. readiness(M03)가 읽는다.</summary>
    public bool IsConnected => _connection.IsConnected;

    public TicketConsumeResult Consume(long accountId, string ticket)
    {
        try
        {
            var owner = Guid.NewGuid().ToString("N");
            var result = (RedisResult[])_connection.GetDatabase().ScriptEvaluate(ConsumeScript,
                [$"field-ticket:{TokenHash(ticket)}", $"login-generation:{accountId}", $"online-account:{accountId}"], [owner, _leaseMilliseconds, accountId]);
            var code = result is { Length: > 0 } ? (long)result[0] : -1;
            if (code != 4 || result.Length != 2) return new(null, string.Empty, false, false);
            return TryParseTicket((string)result[1]!, out var parsed)
                ? new(parsed, owner, false, true) : new(null, string.Empty, true, false);
        }
        catch (Exception e) { _logger.LogError(e, "Field ticket consume failed. AccountId={AccountId}", accountId); return new(null, string.Empty, true, false); }
    }

    public bool Renew(long accountId, string owner)
    {
        try { return (long)_connection.GetDatabase().ScriptEvaluate(RenewScript, [$"online-account:{accountId}"], [owner, _leaseMilliseconds]) == 1; }
        catch (Exception e) { _logger.LogWarning(e, "Account lease renewal failed. AccountId={AccountId}", accountId); return false; }
    }

    public void Release(long accountId, string owner)
    {
        try { _connection.GetDatabase().ScriptEvaluate(ReleaseScript, [$"online-account:{accountId}"], [owner]); }
        catch (Exception e) { _logger.LogWarning(e, "Account lease release failed. AccountId={AccountId}", accountId); }
    }

    private static bool TryParseTicket(string value, out FieldTicket ticket)
    {
        ticket = null;
        var parts = value.Split('|');
        if (parts.Length != 7 || !long.TryParse(parts[0], out var accountId) || !long.TryParse(parts[2], out var characterId) || !int.TryParse(parts[3], out var worldId)
            || !int.TryParse(parts[4], out var channelId) || !int.TryParse(parts[5], out var mapId) || accountId <= 0 || characterId <= 0 || worldId <= 0 || channelId <= 0 || mapId <= 0) return false;
        try { ticket = new(accountId, characterId, Encoding.UTF8.GetString(Convert.FromBase64String(parts[6])), worldId, channelId, mapId); return !string.IsNullOrWhiteSpace(ticket.NickName); }
        catch (FormatException) { return false; }
    }

    public void Dispose() => _connection.Dispose();

    private static string TokenHash(string ticket) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(ticket))).ToLowerInvariant();
}
