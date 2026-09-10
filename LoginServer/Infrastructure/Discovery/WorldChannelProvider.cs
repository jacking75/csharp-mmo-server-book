using System.Collections.Generic;
using System.Linq;
using LoginServer.Application.Ports;
using SharedDiscovery;

namespace LoginServer.Infrastructure.Discovery;

/// <summary>
/// 등록소에 올라와 있는 Field 목록에서 채널 번호를 뽑는다(X01·X02).
///
/// 조회를 캐시하지 않는다. 월드 목록과 입장은 자주 오는 요청이 아니고, 캐시를 두면
/// "Field 를 띄웠는데 목록에 안 나온다"가 캐시 수명만큼 이어진다 — 무중단 증설의 요점을 잃는다.
/// </summary>
public sealed class WorldChannelProvider(ServiceRegistry registry) : IWorldChannelProvider
{
    public IReadOnlyList<int> ChannelsOf(int worldId)
        => [.. registry.Lookup(worldId, "field").Select(field => field.ChannelId).Where(channel => channel > 0).Distinct().Order()];
}
