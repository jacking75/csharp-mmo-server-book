using System;
using System.Collections.Generic;
using Microsoft.Extensions.Logging;
using StackExchange.Redis;

namespace GatewayServer.Redis;

/// <summary>
/// 인스턴스 맵의 자리를 나눠 준다.
///
/// 인스턴스 맵은 채널을 사람이 고르지 않는다. 같은 파티는 같은 자리에, 다른 파티는 빈 자리에 넣어야 하고,
/// 그 판정을 Gateway 프로세스마다 따로 하면 같은 파티가 갈라진다. 그래서 Redis 가 주인이다.
///
/// 자리를 <b>마지막 한 명이 나갈 때 반납한다</b>. 자리마다 지금 그 안에 있는 캐릭터 집합을 함께 두고,
/// 나가는 사람을 빼다가 집합이 비면 그때 자리를 지운다. 예전에는 TTL(60초)에만 맡겨서 파티가 나온 뒤에도
/// 그 자리가 한 동안 잠겨 있었다 — 자리 수가 적은 인스턴스에서는 그 시간이 곧 "자리 없음"이었다.
///
/// <b>TTL 은 그대로 둔다.</b> 세는 방식만 쓰면 Gateway 가 죽는 순간 아무도 빼 주지 않아 자리가 영영 잠긴다.
/// 지금은 정상 경로가 즉시 반납하고, 비정상 경로는 TTL 이 늦게라도 낫게 한다 — 둘은 서로를 대신하지 않는다.
/// </summary>
public sealed class InstanceStore(IConnectionMultiplexer redis, ILogger<InstanceStore> logger)
{
    /// <summary>
    /// 자리를 붙잡아 두는 시간. lease 갱신 주기(기본 5초)보다 넉넉히 길어야 한다 —
    /// 갱신 한 번을 놓쳤다고 자리가 풀리면 그 안에서 놀던 파티가 흩어진다.
    /// 정상 경로는 <see cref="Release"/> 가 먼저 반납하므로, 이 값은 비정상 종료의 안전망이다.
    /// </summary>
    public static readonly TimeSpan SlotLifetime = TimeSpan.FromSeconds(60);

    /// <summary>
    /// 마지막 한 명이 나가면 자리를 지운다. 세 키를 한 번의 왕복 안에서 다뤄야 한다 —
    /// 나눠서 하면 "비었다"를 본 뒤 지우기 전에 다른 Gateway 가 새 사람을 넣을 수 있다.
    ///
    /// 자리 값이 이 주인이 아니면 이미 남의 자리다. 그때는 집합에서 빼기만 하고 자리는 건드리지 않는다.
    /// </summary>
    private const string ReleaseScript = @"
redis.call('SREM', KEYS[3], ARGV[2])
if redis.call('SCARD', KEYS[3]) > 0 then return 0 end
redis.call('DEL', KEYS[3])
if redis.call('GET', KEYS[1]) == ARGV[1] then
  redis.call('DEL', KEYS[1])
  redis.call('DEL', KEYS[2])
  return 1
end
return 0";

    private static string SlotKey(int worldId, int mapId, int channelId) => $"instance-slot:{worldId}:{mapId}:{channelId}";
    private static string OwnerKey(int worldId, int mapId, string owner) => $"instance-of:{worldId}:{mapId}:{owner}";

    /// <summary>지금 이 자리 안에 있는 캐릭터 집합. 이것이 비는 순간이 곧 반납 시점이다.</summary>
    private static string MembersKey(int worldId, int mapId, int channelId) => $"instance-members:{worldId}:{mapId}:{channelId}";

    /// <summary>파티에 속해 있으면 파티가, 아니면 캐릭터 자신이 인스턴스의 주인이다.</summary>
    public static string OwnerOf(string partyId, long characterId)
        => string.IsNullOrEmpty(partyId) ? $"c{characterId}" : $"p{partyId}";

    /// <summary>
    /// 이 주인이 들어갈 인스턴스의 채널 번호. 빈 자리가 없으면 0이다.
    /// 이미 쓰던 자리가 있으면 그 자리를 그대로 돌려준다 — 그래서 뒤따라온 파티원이 같은 곳에 들어간다.
    /// </summary>
    public int Acquire(int worldId, int mapId, string owner, long characterId, IReadOnlyList<int> channels)
    {
        try
        {
            var database = redis.GetDatabase();
            var existing = database.StringGet(OwnerKey(worldId, mapId, owner));
            if (existing.HasValue && int.TryParse(existing.ToString(), out var known)
                && database.StringGet(SlotKey(worldId, mapId, known)) == owner)
            {
                Enter(database, worldId, mapId, known, owner, characterId);
                return known;
            }

            foreach (var channelId in channels)
            {
                if (!database.StringSet(SlotKey(worldId, mapId, channelId), owner, SlotLifetime, When.NotExists))
                {
                    continue;
                }

                database.StringSet(OwnerKey(worldId, mapId, owner), channelId, SlotLifetime);
                Enter(database, worldId, mapId, channelId, owner, characterId);
                return channelId;
            }

            return 0;
        }
        catch (RedisException exception)
        {
            logger.LogWarning(exception, "Instance slot acquire failed. Map={MapId} Owner={Owner}", mapId, owner);
            return 0;
        }
    }

    /// <summary>자리를 계속 쓰고 있다고 알린다. 갱신이 멈추면 자리는 TTL 이 지나 저절로 풀린다.</summary>
    public void Refresh(int worldId, int mapId, int channelId, string owner)
    {
        try
        {
            var database = redis.GetDatabase();
            database.KeyExpire(SlotKey(worldId, mapId, channelId), SlotLifetime, CommandFlags.FireAndForget);
            database.KeyExpire(OwnerKey(worldId, mapId, owner), SlotLifetime, CommandFlags.FireAndForget);
            database.KeyExpire(MembersKey(worldId, mapId, channelId), SlotLifetime, CommandFlags.FireAndForget);
        }
        catch (RedisException exception)
        {
            logger.LogWarning(exception, "Instance slot refresh failed. Map={MapId} Owner={Owner}", mapId, owner);
        }
    }

    /// <summary>
    /// 이 캐릭터가 자리에서 나갔다. 마지막 한 명이었으면 자리까지 반납하고 true 다.
    /// 인스턴스 맵이 아닌 곳에서 부르면 아무 일도 하지 않는다 — 호출하는 쪽이 맵 종류를 먼저 본다.
    /// </summary>
    public bool Release(int worldId, int mapId, int channelId, string owner, long characterId)
    {
        try
        {
            var released = (long)redis.GetDatabase().ScriptEvaluate(ReleaseScript,
                [SlotKey(worldId, mapId, channelId), OwnerKey(worldId, mapId, owner), MembersKey(worldId, mapId, channelId)],
                [owner, characterId]);
            if (released == 1)
            {
                logger.LogInformation("Instance slot released. Map={MapId} Channel={ChannelId} Owner={Owner}", mapId, channelId, owner);
            }

            return released == 1;
        }
        catch (RedisException exception)
        {
            // 반납하지 못해도 TTL 이 늦게라도 걷어간다. 여기서 예외를 퍼뜨려 퇴장 절차를 막지 않는다.
            logger.LogWarning(exception, "Instance slot release failed. Map={MapId} Owner={Owner}", mapId, owner);
            return false;
        }
    }

    private static void Enter(IDatabase database, int worldId, int mapId, int channelId, string owner, long characterId)
    {
        var members = MembersKey(worldId, mapId, channelId);
        database.SetAdd(members, characterId);
        database.KeyExpire(members, SlotLifetime);
        database.KeyExpire(SlotKey(worldId, mapId, channelId), SlotLifetime);
        database.KeyExpire(OwnerKey(worldId, mapId, owner), SlotLifetime);
    }
}
