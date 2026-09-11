using System.Threading.Tasks;
using LoginServer.Api.Dto;
using LoginServer.Application.Services;
using LoginServer.Domain;
using Microsoft.AspNetCore.Mvc;

namespace LoginServer.Api.Controllers;

[ApiController]
[Route("[controller]")]
public class CreateCharacterController : ControllerBase
{
    private readonly CreateCharacterService _service;

    public CreateCharacterController(CreateCharacterService service)
    {
        _service = service;
    }

    [HttpPost]
    public async Task<PkCreateCharacterResp> Post(PkCreateCharacterReq request)
    {
        var userInfo = (UserInfo)HttpContext.Items[nameof(UserInfo)];
        var result = await _service.CreateAsync(userInfo.AccountId, request.WorldId, request.CreateCharacterInfo);
        return new PkCreateCharacterResp { Result = result };
    }
}
