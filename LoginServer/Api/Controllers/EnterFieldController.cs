using System.Threading.Tasks;
using LoginServer.Api.Dto;
using LoginServer.Application.Services;
using Microsoft.AspNetCore.Mvc;
using LoginServer.Domain;

namespace LoginServer.Api.Controllers;

[ApiController]
[Route("[controller]")]
public class EnterFieldController : ControllerBase
{
    private readonly EnterFieldService _service;

    public EnterFieldController(EnterFieldService service)
    {
        _service = service;
    }

    [HttpPost]
    public async Task<PkEnterFieldRes> Post(PkEnterFieldReq request)
    {
        var userInfo = (UserInfo)HttpContext.Items[nameof(UserInfo)];

        var result = await _service.EnterAsync(request.AccountId, request.WorldId, request.NickName, userInfo);

        return new PkEnterFieldRes
        {
            Result = result.Result,
            EnterFieldToken = result.EnterFieldToken,
            WorldAddressIp = result.WorldAddressIp,
            WorldAddressPort = result.WorldAddressPort
        };
    }
}
