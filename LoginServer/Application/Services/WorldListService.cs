using System.Collections.Generic;
using System.Linq;
using LoginServer.Application.Ports;

namespace LoginServer.Application.Services;

public class WorldListService
{
    private readonly IMasterDataProvider _master;

    public WorldListService(IMasterDataProvider master)
    {
        _master = master;
    }

    public IReadOnlyList<WorldSummary> GetWorlds()
    {
        return _master.GetWorlds()
            .Select(w => new WorldSummary { Id = w.WorldId, Name = w.WorldName })
            .ToList();
    }
}
