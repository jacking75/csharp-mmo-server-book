using System.Linq;
using LoginServer.Api.Dto;
using LoginServer.Application.Services;
using Microsoft.AspNetCore.Mvc;

namespace LoginServer.Api.Controllers;

[ApiController]
[Route("[controller]")]
public class WorldListController : ControllerBase
{
    private readonly WorldListService _service;

    public WorldListController(WorldListService service)
    {
        _service = service;
    }

    [HttpPost]
    public PkWorldListRes Post(PkWorldListReq request)
    {
        var worlds = _service.GetWorlds();

        return new PkWorldListRes
        {
            WorldList = worlds.Select(w => new WorldInfo { Id = w.Id, Name = w.Name, Channels = w.Channels }).ToList()
        };
    }
}
