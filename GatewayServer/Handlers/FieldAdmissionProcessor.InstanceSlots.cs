using GatewayServer.Redis;

namespace GatewayServer.Handlers;

// 인스턴스 맵의 자리 배정·유지·반납.
public sealed partial class FieldAdmissionProcessor
{
    /// <summary>
    /// 이 사람이 그 맵에서 서야 할 채널. 자리가 없으면 0이다.
    ///
    /// 보통 맵은 채널이 그대로 이어진다 — 1채널 마을에서 나오면 1채널 들판이다.
    /// 인스턴스 맵만 규칙이 다르다. 파티가 주인이고, 같은 주인은 늘 같은 자리로 돌아간다.
    /// </summary>
    private int ResolveChannel(int mapId, ConnectedUser user)
    {
        if (!SharedWorld.MapCatalog.IsInstanced(mapId))
        {
            return user.ChannelId;
        }

        var owner = InstanceOwnerOf(user);
        return _instances.Acquire(_options.WorldId, mapId, owner, user.CharacterId, _routes.ChannelsOf(mapId));
    }

    /// <summary>인스턴스 맵에 서 있는 동안 자리를 계속 붙잡는다. 갱신이 멈추면 TTL 이 지나 자리가 풀린다.</summary>
    private void RefreshInstanceSlot(ConnectedUser user)
    {
        if (!SharedWorld.MapCatalog.IsInstanced(user.MapId))
        {
            return;
        }

        _instances.Refresh(_options.WorldId, user.MapId, user.ChannelId, InstanceOwnerOf(user));
    }

    /// <summary>
    /// 인스턴스 맵에서 이 사람이 빠졌다. 마지막 한 명이면 자리가 곧바로 풀린다.
    ///
    /// 나가는 길이 여럿이라 부르는 자리도 여럿이다 — 정식 퇴장·정상 종료·강퇴는 <see cref="Leave"/> 가,
    /// 다른 맵으로 넘어가는 것은 <see cref="TransferAsync"/> 가 부른다. 끊긴 채 붙잡아 둔 입장은
    /// 아직 나간 것이 아니므로 여기를 부르지 않는다 — 그쪽은 계속 자리를 붙잡는다.
    /// </summary>
    private void ReleaseInstanceSlot(ConnectedUser user, int mapId, int channelId)
    {
        if (!SharedWorld.MapCatalog.IsInstanced(mapId))
        {
            return;
        }

        _instances.Release(_options.WorldId, mapId, channelId, InstanceOwnerOf(user), user.CharacterId);
    }

    private string InstanceOwnerOf(ConnectedUser user)
    {
        var partyId = _parties.Find(_options.WorldId, user.CharacterId)?.PartyId ?? string.Empty;
        return InstanceStore.OwnerOf(partyId, user.CharacterId);
    }
}
