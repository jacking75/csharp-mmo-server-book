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
