using System.Threading.Tasks;
using LoginServer.Api.Dto;
using LoginServer.Application.Services;
using Microsoft.AspNetCore.Mvc;

namespace LoginServer.Api.Controllers;

[ApiController]
[Route("[controller]")]
public class CreateAccountController : ControllerBase
{
    private readonly CreateAccountService _service;

    public CreateAccountController(CreateAccountService service)
    {
        _service = service;
    }

    [HttpPost]
    public async Task<PkCreateAccountRes> Post(PkCreateAccountReq request)
    {
        var result = await _service.CreateAsync(request.Email, request.Password);
        return new PkCreateAccountRes { Result = result };
    }
}
