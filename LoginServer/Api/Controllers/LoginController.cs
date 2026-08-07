using System.Threading.Tasks;
using LoginServer.Api.Dto;
using LoginServer.Application.Services;
using Microsoft.AspNetCore.Mvc;

namespace LoginServer.Api.Controllers;

[ApiController]
[Route("[controller]")]
public class LoginController : ControllerBase
{
    private readonly LoginService _service;

    public LoginController(LoginService service)
    {
        _service = service;
    }

    [HttpPost]
    public async Task<PkLoginResponse> Post(PkLoginRequest request)
    {
        var result = await _service.LoginAsync(request.Email, request.Password);
        return new PkLoginResponse
        {
            Result = result.Result,
            AccountId = result.AccountId,
            AuthToken = result.AuthToken
        };
    }
}
