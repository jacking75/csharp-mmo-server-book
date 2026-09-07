using System;
using System.Text;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using StackExchange.Redis;

namespace GatewayServer.Redis;

public sealed record FieldTicket(long CharacterId, string NickName, int WorldId, int ChannelId, int MapId);
public sealed record TicketConsumeResult(FieldTicket Ticket, string OwnerToken, bool StoreError, bool Accepted);

public sealed class RedisTokenStore : IDisposable
{
    private const string ConsumeScript = "local value=redis.call('GET',KEYS[1]); if not value then return {0} end; local expected=redis.call('GET',KEYS[2]); if not expected then return {1} end; local sep=string.find(value,'|'); if not sep or string.sub(value,1,sep-1) ~= expected then return {2} end; if not redis.call('SET',KEYS[3],ARGV[1],'NX','PX',ARGV[2]) then return {3} end; redis.call('DEL',KEYS[1]); return {4,value}";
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

    public TicketConsumeResult Consume(long accountId, string ticket)
    {
        try
        {
            var owner = Guid.NewGuid().ToString("N");
            var result = (RedisResult[])_connection.GetDatabase().ScriptEvaluate(ConsumeScript,
                [$"field-ticket:{accountId}:{ticket}", $"login-generation:{accountId}", $"online-account:{accountId}"], [owner, _leaseMilliseconds]);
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
        if (parts.Length != 6 || !long.TryParse(parts[1], out var characterId) || !int.TryParse(parts[2], out var worldId)
            || !int.TryParse(parts[3], out var channelId) || !int.TryParse(parts[4], out var mapId) || characterId <= 0 || worldId <= 0 || channelId <= 0 || mapId <= 0) return false;
        try { ticket = new(characterId, Encoding.UTF8.GetString(Convert.FromBase64String(parts[5])), worldId, channelId, mapId); return !string.IsNullOrWhiteSpace(ticket.NickName); }
        catch (FormatException) { return false; }
    }

    public void Dispose() => _connection.Dispose();
}
