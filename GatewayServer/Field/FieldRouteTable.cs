using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace GatewayServer.Field;

/// <summary>
/// 이 Gateway 가 붙을 수 있는 Field 목록.
///
/// 두 가지가 바뀌었다.
///
/// 하나, 열쇠가 <c>MapId</c> 하나에서 <c>(MapId, ChannelId)</c> 로 바뀌었다. 예전에는 맵당 Field 가
/// 정확히 한 대여야 했고, 그래서 한 맵의 인원 상한이 곧 Field 한 대의 상한이었다.
///
/// 둘, 목록이 <b>설정이 아니라 등록소</b>에서 온다. 예전에는 Gateway 의 appsettings 에 Field 주소가
/// 박혀 있어서 Field 를 한 대 더 띄우려면 Gateway 를 다시 띄워야 했다 — 그 순간 접속자가 전부 끊긴다.
/// 지금은 <see cref="FieldRouteDiscovery"/> 가 주기적으로 등록소를 읽어 이 표를 갈아 끼운다.
///
/// 표는 통째로 교체한다. 읽는 쪽이 여러 스레드라 부분 수정은 잠금이 필요하지만, 통째 교체는
/// 참조 하나를 바꾸는 것이라 읽는 쪽이 늘 일관된 한 벌을 본다.
/// </summary>
public sealed class FieldRouteTable
{
    private IReadOnlyDictionary<(int MapId, int ChannelId), FieldRouteOptions> _routes =
        new Dictionary<(int, int), FieldRouteOptions>();

    public bool TryGet(int mapId, int channelId, out FieldRouteOptions route)
        => Volatile.Read(ref _routes).TryGetValue((mapId, channelId), out route!);

    public IReadOnlyCollection<FieldRouteOptions> Routes => [.. Volatile.Read(ref _routes).Values];

    /// <summary>이 맵에 열려 있는 채널 번호. 인스턴스 자리를 고를 때 이 목록에서 고른다.</summary>
    public IReadOnlyList<int> ChannelsOf(int mapId)
        => [.. Volatile.Read(ref _routes).Keys.Where(key => key.MapId == mapId).Select(key => key.ChannelId).Order()];

    /// <summary>
    /// 발견한 Field 목록으로 표를 갈아 끼운다. 바뀐 것이 있으면 true 다.
    /// 같은 (맵, 채널)을 두 프로세스가 주장하면 <b>둘 다 버린다</b> — 어느 쪽이 맞는지 알 방법이 없고,
    /// 아무 쪽이나 고르면 그 채널의 플레이어가 두 월드로 갈라진다.
    /// </summary>
    public bool Update(IReadOnlyCollection<FieldRouteOptions> discovered)
    {
        var accepted = discovered
            .Where(route => route.IsValid())
            .GroupBy(route => (route.MapId, route.ChannelId))
            .Where(group => group.Count() == 1)
            .ToDictionary(group => group.Key, group => group.Single());

        var current = Volatile.Read(ref _routes);
        if (accepted.Count == current.Count && accepted.All(entry =>
                current.TryGetValue(entry.Key, out var existing) && existing.SameEndpoint(entry.Value)))
        {
            return false;
        }

        Volatile.Write(ref _routes, accepted);
        return true;
    }
}
