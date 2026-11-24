using System.Threading.Tasks;
using LoginServer.Api.Dto;
using LoginServer.Application.Ports;
using LoginServer.Domain;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;

namespace LoginServer.Api.Controllers;

/// <summary>
/// 로그아웃. 인증은 미들웨어가 이미 끝냈으므로(남의 토큰으로는 여기까지 오지 못한다) 세션만 지운다.
/// 이미 입장 티켓을 받아 접속한 세션은 끊지 않는다 — 접속 종료는 운영 API의 kick이 맡는다.
/// </summary>
[ApiController]
[Route("[controller]")]
public class LogoutController : ControllerBase
{
    private readonly IRedisStore _redis;
    private readonly ILogger<LogoutController> _logger;

    public LogoutController(IRedisStore redis, ILogger<LogoutController> logger)
    {
        _redis = redis;
        _logger = logger;
    }

    [HttpPost]
    public async Task<PkLogoutResponse> Post(PkLogoutRequest request)
    {
        var userInfo = (UserInfo)HttpContext.Items[nameof(UserInfo)];
        var result = await _redis.RevokeAccountInfo(userInfo.AccountId);
        if (result == ErrorCode.None)
        {
            _logger.LogInformation("[Logout] AccountId: {AccountId}", userInfo.AccountId);
        }

        return new PkLogoutResponse { Result = result };
    }
}
