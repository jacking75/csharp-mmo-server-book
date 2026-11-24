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
public sealed partial class PartyStore(IConnectionMultiplexer redis, GatewayOptions options, ILogger<PartyStore> logger)
{
    private readonly MessageSigner _signer = new(options.GatewayBusKey);

    /// <summary>파티 최대 인원. 넘으면 수락이 거절된다.</summary>
    public const int MaxMembers = 4;

    private static readonly TimeSpan InviteLifetime = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan PartyLifetime = TimeSpan.FromHours(24);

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
        catch (RedisException exception)
        {
            logger.LogWarning(exception, "Party lookup failed. Character={CharacterId}", characterId);
            return null;
        }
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
        try
        {
            return redis.GetDatabase().StringSet(InviteKey(worldId, targetCharacterId), partyId, InviteLifetime);
        }
        catch (RedisException exception)
        {
            logger.LogWarning(exception, "Party invite failed. Target={CharacterId}", targetCharacterId);
            return false;
        }
    }

    public string TakeInvite(int worldId, long characterId)
    {
        try
        {
            var value = redis.GetDatabase().StringGetDelete(InviteKey(worldId, characterId));
            return value.HasValue ? value.ToString() : null;
        }
        catch (RedisException exception)
        {
            logger.LogWarning(exception, "Party invite lookup failed. Character={CharacterId}", characterId);
            return null;
        }
    }

    public void ClearInvite(int worldId, long characterId)
    {
        try
        {
            redis.GetDatabase().KeyDelete(InviteKey(worldId, characterId));
        }
        catch (RedisException exception)
        {
            logger.LogWarning(exception, "Party invite clear failed. Character={CharacterId}", characterId);
        }
    }

    public void Publish(PartyBroadcast broadcast)
    {
        try
        {
            redis.GetSubscriber().Publish(RedisChannel.Literal(PartyBusChannel.Name), _signer.Wrap(JsonSerializer.Serialize(broadcast)));
        }
        catch (RedisException exception)
        {
            logger.LogWarning(exception, "Party publish failed. Kind={Kind}", broadcast.Kind);
        }
    }

    public static IReadOnlyList<long> MemberIds(PartyStateData state)
        => state is null ? [] : [.. state.Members.Select(member => member.CharacterId)];
}
