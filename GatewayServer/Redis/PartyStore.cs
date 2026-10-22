using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

using Microsoft.Extensions.Logging;

using SharedProtocol;
using StackExchange.Redis;

namespace GatewayServer.Redis;

/// <summary>
/// 파티 상태의 주인.
///
/// 파티원은 여러 Field와 여러 Gateway에 흩어져 있으므로 어느 프로세스의 메모리도 주인이 될 수 없다.
/// Redis에 두면 어느 Gateway가 명령을 받든 같은 상태를 보고, 프로세스가 죽어도 파티가 사라지지 않는다.
/// DB가 아니라 Redis인 이유는 파티가 초 단위로 만들어지고 사라지는 휘발성 상태이고,
/// 서버 전체가 내려가면 어차피 다시 모여야 하기 때문이다.
///
/// 두 키를 함께 고쳐야 하므로(파티 본문과 "이 캐릭터가 어느 파티인가") 쓰기는 전부 Lua로 원자적으로 한다.
/// 두 명이 동시에 서로를 초대·수락하면 그 사이가 곧 파티 두 개가 생기는 자리다.
/// </summary>
public sealed class PartyStore(IConnectionMultiplexer redis, GatewayOptions options, ILogger<PartyStore> logger)
{
    private readonly MessageSigner _signer = new(options.GatewayBusKey);

    /// <summary>파티 최대 인원. 넘으면 수락이 거절된다.</summary>
    public const int MaxMembers = 4;

    private static readonly TimeSpan InviteLifetime = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan PartyLifetime = TimeSpan.FromHours(24);

    // 읽은 뒤 쓰기까지 사이에 다른 Gateway가 본문을 바꾸면 그 변경을 덮어쓴다(갱신 손실).
    // 그래서 본문을 읽었을 때의 값(ARGV[4])과 지금 값이 같을 때만 쓰고, 다르면 -2로 알려 호출자가 다시 읽게 한다.
    private const int MaxWriteAttempts = 5;
    private const long ConflictResult = -2;

    // 파티 본문을 쓰고 "이 캐릭터의 파티" 색인을 함께 건다. 이미 다른 파티에 속해 있으면 아무것도 하지 않는다.
    private const string JoinScript = @"
if redis.call('EXISTS', KEYS[2]) == 1 then return 0 end
local raw = redis.call('GET', KEYS[1])
if not raw then return -1 end
if raw ~= ARGV[4] then return -2 end
redis.call('SET', KEYS[1], ARGV[1], 'EX', ARGV[3])
redis.call('SET', KEYS[2], ARGV[2], 'EX', ARGV[3])
return 1";

    // 본문과 색인을 함께 지운다. 남은 사람이 없으면 본문도 지운다.
    private const string LeaveScript = @"
if redis.call('GET', KEYS[2]) ~= ARGV[2] then return 0 end
if redis.call('GET', KEYS[1]) ~= ARGV[4] then return -2 end
redis.call('DEL', KEYS[2])
if ARGV[1] == '' then redis.call('DEL', KEYS[1]) else redis.call('SET', KEYS[1], ARGV[1], 'EX', ARGV[3]) end
return 1";

    private static string PartyKey(string partyId) => $"party:{partyId}";
    private static string MemberKey(int worldId, long characterId) => $"party-of:{worldId}:{characterId}";
    private static string InviteKey(int worldId, long characterId) => $"party-invite:{worldId}:{characterId}";

    public PartyStateData Find(int worldId, long characterId)
    {
        try
        {
            var partyId = redis.GetDatabase().StringGet(MemberKey(worldId, characterId));
            return partyId.HasValue ? Read(partyId.ToString()) : null;
        }
        catch (RedisException exception) { logger.LogWarning(exception, "Party lookup failed. Character={CharacterId}", characterId); return null; }
    }

    private string ReadRaw(string partyId)
    {
        var raw = redis.GetDatabase().StringGet(PartyKey(partyId));
        return raw.HasValue ? raw.ToString() : null;
    }

    public PartyStateData Read(string partyId)
    {
        try
        {
            var raw = redis.GetDatabase().StringGet(PartyKey(partyId));
            return raw.HasValue ? JsonSerializer.Deserialize<PartyStateData>(raw.ToString()) : null;
        }
        catch (Exception exception) when (exception is RedisException or JsonException)
        {
            logger.LogWarning(exception, "Party read failed. Party={PartyId}", partyId);
            return null;
        }
    }

    /// <summary>초대장을 남긴다. 수락은 이 초대장이 살아 있을 때만 통한다 — 오래된 초대로 남의 파티에 끼지 못하게.</summary>
    public bool Invite(int worldId, long targetCharacterId, string partyId)
    {
        try { return redis.GetDatabase().StringSet(InviteKey(worldId, targetCharacterId), partyId, InviteLifetime); }
        catch (RedisException exception) { logger.LogWarning(exception, "Party invite failed. Target={CharacterId}", targetCharacterId); return false; }
    }

    public string TakeInvite(int worldId, long characterId)
    {
        try
        {
            var value = redis.GetDatabase().StringGetDelete(InviteKey(worldId, characterId));
            return value.HasValue ? value.ToString() : null;
        }
        catch (RedisException exception) { logger.LogWarning(exception, "Party invite lookup failed. Character={CharacterId}", characterId); return null; }
    }

    public void ClearInvite(int worldId, long characterId)
    {
        try { redis.GetDatabase().KeyDelete(InviteKey(worldId, characterId)); }
        catch (RedisException exception) { logger.LogWarning(exception, "Party invite clear failed. Character={CharacterId}", characterId); }
    }

    /// <summary>파티를 새로 만든다. 만든 사람이 파티장이다. 이미 파티에 속해 있으면 null이다.</summary>
    public PartyStateData Create(int worldId, long leaderCharacterId, string leaderName)
    {
        var state = new PartyStateData
        {
            PartyId = Guid.NewGuid().ToString("N"),
            WorldId = worldId,
            LeaderCharacterId = leaderCharacterId,
            Members = [new PartyMemberData { CharacterId = leaderCharacterId, Name = leaderName }],
        };

        try
        {
            var database = redis.GetDatabase();
            // 본문을 먼저 만들어야 Lua가 "없는 파티"로 보지 않는다. 색인이 걸리지 않으면 본문은 지운다.
            var raw = JsonSerializer.Serialize(state);
            database.StringSet(PartyKey(state.PartyId), raw, PartyLifetime);
            var result = (long)database.ScriptEvaluate(JoinScript,
                [PartyKey(state.PartyId), MemberKey(worldId, leaderCharacterId)],
                [raw, state.PartyId, (long)PartyLifetime.TotalSeconds, raw]);
            if (result == 1) { RefreshLifetime(state); return state; }
            database.KeyDelete(PartyKey(state.PartyId));
            return null;
        }
        catch (RedisException exception) { logger.LogWarning(exception, "Party create failed. Leader={CharacterId}", leaderCharacterId); return null; }
    }

    /// <summary>파티에 넣는다. 이미 다른 파티에 있거나 파티가 사라졌으면 null이다.</summary>
    public PartyStateData Join(string partyId, int worldId, long characterId, string name)
    {
        try
        {
            // 읽은 값이 그대로일 때만 쓴다. 다른 사람이 먼저 들어왔으면(-2) 다시 읽어 그 위에 더한다.
            for (var attempt = 0; attempt < MaxWriteAttempts; attempt++)
            {
                var raw = ReadRaw(partyId);
                var state = raw is null ? null : JsonSerializer.Deserialize<PartyStateData>(raw);
                if (state is null || state.WorldId != worldId || state.Members.Count >= MaxMembers) return null;
                if (state.Members.Any(member => member.CharacterId == characterId)) return state;
                state.Members.Add(new PartyMemberData { CharacterId = characterId, Name = name });

                var result = (long)redis.GetDatabase().ScriptEvaluate(JoinScript,
                    [PartyKey(partyId), MemberKey(worldId, characterId)],
                    [JsonSerializer.Serialize(state), partyId, (long)PartyLifetime.TotalSeconds, raw]);
                if (result == ConflictResult) continue;
                if (result != 1) return null;
                RefreshLifetime(state);
                return state;
            }
            logger.LogWarning("Party join gave up after repeated conflicts. Party={PartyId} Character={CharacterId}", partyId, characterId);
            return null;
        }
        catch (Exception exception) when (exception is RedisException or JsonException)
        {
            logger.LogWarning(exception, "Party join failed. Character={CharacterId}", characterId);
            return null;
        }
    }

    /// <summary>파티에서 뺀다. 남은 사람이 한 명 이하면 파티를 지운다 — 혼자 남은 파티는 파티가 아니다.</summary>
    public PartyStateData Leave(string partyId, int worldId, long characterId)
    {
        try
        {
            for (var attempt = 0; attempt < MaxWriteAttempts; attempt++)
            {
                var raw = ReadRaw(partyId);
                var state = raw is null ? null : JsonSerializer.Deserialize<PartyStateData>(raw);
                if (state is null) return null;
                state.Members.RemoveAll(member => member.CharacterId == characterId);
                var survives = state.Members.Count >= 2;
                if (survives && state.LeaderCharacterId == characterId) state.LeaderCharacterId = state.Members[0].CharacterId;

                var result = (long)redis.GetDatabase().ScriptEvaluate(LeaveScript,
                    [PartyKey(partyId), MemberKey(worldId, characterId)],
                    [survives ? JsonSerializer.Serialize(state) : string.Empty, partyId, (long)PartyLifetime.TotalSeconds, raw]);
                if (result == ConflictResult) continue;
                if (survives) { RefreshLifetime(state); return state; }
                // 마지막 한 명의 색인도 함께 걷는다. 그러지 않으면 사라진 파티를 가리키는 색인이 남는다.
                foreach (var member in state.Members) redis.GetDatabase().KeyDelete(MemberKey(worldId, member.CharacterId));
                return null;
            }
            logger.LogWarning("Party leave gave up after repeated conflicts. Party={PartyId} Character={CharacterId}", partyId, characterId);
            return null;
        }
        catch (Exception exception) when (exception is RedisException or JsonException)
        {
            logger.LogWarning(exception, "Party leave failed. Character={CharacterId}", characterId);
            return null;
        }
    }

    /// <summary>파티를 통째로 지운다. 파티장만 할 수 있다(호출 전에 확인한다).</summary>
    public void Disband(PartyStateData state)
    {
        try
        {
            var database = redis.GetDatabase();
            foreach (var member in state.Members) database.KeyDelete(MemberKey(state.WorldId, member.CharacterId));
            database.KeyDelete(PartyKey(state.PartyId));
        }
        catch (RedisException exception) { logger.LogWarning(exception, "Party disband failed. Party={PartyId}", state.PartyId); }
    }

    public void Publish(PartyBroadcast broadcast)
    {
        try { redis.GetSubscriber().Publish(RedisChannel.Literal(PartyBusChannel.Name), _signer.Wrap(JsonSerializer.Serialize(broadcast))); }
        catch (RedisException exception) { logger.LogWarning(exception, "Party publish failed. Kind={Kind}", broadcast.Kind); }
    }

    public static IReadOnlyList<long> MemberIds(PartyStateData state)
        => state is null ? [] : [.. state.Members.Select(member => member.CharacterId)];

    private void RefreshLifetime(PartyStateData state)
    {
        var database = redis.GetDatabase();
        database.KeyExpire(PartyKey(state.PartyId), PartyLifetime);
        foreach (var member in state.Members)
            database.KeyExpire(MemberKey(state.WorldId, member.CharacterId), PartyLifetime);
    }
}
