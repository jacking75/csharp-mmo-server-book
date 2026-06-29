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
        var (errorCode, accountId) = await _accounts.VerifyAccount(email, password);
        if (errorCode != ErrorCode.None)
        {
            return new LoginResult { Result = errorCode };
        }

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
