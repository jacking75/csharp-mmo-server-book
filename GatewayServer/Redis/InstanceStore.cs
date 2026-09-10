using System;
using System.Collections.Generic;
using Microsoft.Extensions.Logging;
using StackExchange.Redis;

namespace GatewayServer.Redis;

/// <summary>
/// 인스턴스 맵의 자리를 나눠 준다(X01).
///
/// 인스턴스 맵은 채널을 사람이 고르지 않는다. 같은 파티는 같은 자리에, 다른 파티는 빈 자리에 넣어야 하고,
/// 그 판정을 Gateway 프로세스마다 따로 하면 같은 파티가 갈라진다. 그래서 Redis 가 주인이다.
///
/// 자리는 <b>TTL 로 반납된다.</b> "마지막 한 명이 나갔는가"를 세는 대신, 자리를 쓰는 동안 Gateway 의
/// lease 갱신 주기가 TTL 을 계속 밀어 준다. 아무도 없으면 아무도 밀지 않으므로 저절로 풀린다 —
/// 세는 방식은 Gateway 가 죽는 순간 자리가 영영 잠기지만, 이 방식은 저절로 낫는다.
/// </summary>
public sealed class InstanceStore(IConnectionMultiplexer redis, ILogger<InstanceStore> logger)
{
    /// <summary>
    /// 자리를 붙잡아 두는 시간. lease 갱신 주기(기본 5초)보다 넉넉히 길어야 한다 —
    /// 갱신 한 번을 놓쳤다고 자리가 풀리면 그 안에서 놀던 파티가 흩어진다.
    /// </summary>
    public static readonly TimeSpan SlotLifetime = TimeSpan.FromSeconds(60);

    private static string SlotKey(int worldId, int mapId, int channelId) => $"instance-slot:{worldId}:{mapId}:{channelId}";
    private static string OwnerKey(int worldId, int mapId, string owner) => $"instance-of:{worldId}:{mapId}:{owner}";

    /// <summary>파티에 속해 있으면 파티가, 아니면 캐릭터 자신이 인스턴스의 주인이다.</summary>
    public static string OwnerOf(string partyId, long characterId)
        => string.IsNullOrEmpty(partyId) ? $"c{characterId}" : $"p{partyId}";

    /// <summary>
    /// 이 주인이 들어갈 인스턴스의 채널 번호. 빈 자리가 없으면 0이다.
    /// 이미 쓰던 자리가 있으면 그 자리를 그대로 돌려준다 — 그래서 뒤따라온 파티원이 같은 곳에 들어간다.
    /// </summary>
    public int Acquire(int worldId, int mapId, string owner, IReadOnlyList<int> channels)
    {
        try
        {
            var database = redis.GetDatabase();
            var existing = database.StringGet(OwnerKey(worldId, mapId, owner));
            if (existing.HasValue && int.TryParse(existing.ToString(), out var known)
                && database.StringGet(SlotKey(worldId, mapId, known)) == owner)
            {
                Refresh(worldId, mapId, known, owner);
                return known;
            }

            foreach (var channelId in channels)
            {
                if (!database.StringSet(SlotKey(worldId, mapId, channelId), owner, SlotLifetime, When.NotExists)) continue;
                database.StringSet(OwnerKey(worldId, mapId, owner), channelId, SlotLifetime);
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
        }
        catch (RedisException exception)
        {
            logger.LogWarning(exception, "Instance slot refresh failed. Map={MapId} Owner={Owner}", mapId, owner);
        }
    }
}
