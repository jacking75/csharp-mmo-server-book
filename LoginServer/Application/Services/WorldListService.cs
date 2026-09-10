using System.Collections.Generic;
using System.Linq;
using LoginServer.Application.Ports;

namespace LoginServer.Application.Services;

public class WorldListService
{
    private readonly IMasterDataProvider _master;
    private readonly IWorldChannelProvider _channels;

    public WorldListService(IMasterDataProvider master, IWorldChannelProvider channels)
    {
        _master = master;
        _channels = channels;
    }

    public IReadOnlyList<WorldSummary> GetWorlds()
    {
        // 월드는 기획 자료(Master DB)가 정하고, 그 안의 채널은 지금 떠 있는 Field 가 정한다(X01).
        return _master.GetWorlds()
            .Select(w => new WorldSummary { Id = w.WorldId, Name = w.WorldName, Channels = [.. _channels.ChannelsOf(w.WorldId)] })
            .ToList();
    }
}
