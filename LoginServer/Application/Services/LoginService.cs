using System;
using System.Threading.Tasks;
using LoginServer.Application.Ports;
using LoginServer.Domain;
using Microsoft.Extensions.Logging;

namespace LoginServer.Application.Services;

public class LoginService
{
    private readonly IAccountRepository _accounts;
    private readonly IRedisStore _redis;
    private readonly ILogger<LoginService> _logger;

    public LoginService(IAccountRepository accounts, IRedisStore redis, ILogger<LoginService> logger)
    {
        _accounts = accounts;
        _redis = redis;
        _logger = logger;
    }

    public async Task<LoginResult> LoginAsync(String email, String password)
    {
        // 잠긴 계정은 해시 계산조차 하지 않는다. PBKDF2 21만 회는 일부러 비싼 연산이라
        // 그것을 계속 돌리게 두면 잠금이 오히려 자원 소모 통로가 된다(S01·S03).
        if (await _redis.IsLoginLockedAsync(email))
        {
            _logger.LogWarning("[Login] locked account attempted. Email: {Email}", email);
            return new LoginResult { Result = ErrorCode.LoginFailLocked };
        }

        var (errorCode, accountId) = await _accounts.VerifyAccount(email, password);
        if (errorCode != ErrorCode.None)
        {
            var locked = await _redis.RecordLoginFailureAsync(email);
            return new LoginResult { Result = locked ? ErrorCode.LoginFailLocked : errorCode };
        }

        await _redis.ClearLoginFailuresAsync(email);
        var authToken = Security.CreateAuthToken();

        errorCode = await _redis.SetAccountInfo(accountId, authToken);
        if (errorCode != ErrorCode.None)
        {
            return new LoginResult { Result = errorCode };
        }

        _logger.LogInformation("[Login] Email: {Email}, AccountId: {AccountId}", email, accountId);

        return new LoginResult { Result = ErrorCode.None, AccountId = accountId, AuthToken = authToken };
    }
}
