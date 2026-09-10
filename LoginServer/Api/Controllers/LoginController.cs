using System.Threading.Tasks;
using LoginServer.Api.Dto;
using LoginServer.Application.Services;
using LoginServer.Api;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace LoginServer.Api.Controllers;

[ApiController]
[Route("[controller]")]
// 인증 전 경로라 호출한 곳 단위로 분당 횟수를 제한한다(S03).
[EnableRateLimiting(RateLimitPolicies.Auth)]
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
        var result = await _service.LoginAsync(request.Email, request.Password, request.ClientVersion);
        return new PkLoginResponse
        {
            Result = result.Result,
            AccountId = result.AccountId,
            AuthToken = result.AuthToken,
            ClientUpdateUrl = result.ClientUpdateUrl
        };
    }
}
