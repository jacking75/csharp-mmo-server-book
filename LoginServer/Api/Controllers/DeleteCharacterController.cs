using System.Threading.Tasks;
using LoginServer.Api.Dto;
using LoginServer.Application.Services;
using LoginServer.Domain;
using Microsoft.AspNetCore.Mvc;

namespace LoginServer.Api.Controllers;

[ApiController]
[Route("[controller]")]
public class DeleteCharacterController : ControllerBase
{
    private readonly DeleteCharacterService _service;

    public DeleteCharacterController(DeleteCharacterService service)
    {
        _service = service;
    }

    [HttpPost]
    public async Task<PkDeleteCharacterRes> Delete(PkDeleteCharacterReq request)
    {
        var userInfo = (UserInfo)HttpContext.Items[nameof(UserInfo)];
        var result = await _service.DeleteAsync(userInfo.AccountId, request.NickName, request.WorldId);
        return new PkDeleteCharacterRes { Result = result };
    }
}
