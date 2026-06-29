using System;
using System.Threading.Tasks;
using LoginServer.Application.Ports;
using LoginServer.Domain;
using Microsoft.Extensions.Logging;

namespace LoginServer.Application.Services;

public class CreateAccountService
{
    private readonly IAccountRepository _accounts;
    private readonly ILogger<CreateAccountService> _logger;

    public CreateAccountService(IAccountRepository accounts, ILogger<CreateAccountService> logger)
    {
        _accounts = accounts;
        _logger = logger;
    }

    public async Task<ErrorCode> CreateAsync(String email, String password)
    {
        var (errorCode, accountId) = await _accounts.CreateAccountAsync(email, password);
        if (errorCode != ErrorCode.None)
        {
            return errorCode;
        }

        _logger.LogInformation("[CreateAccount] Email: {Email}, AccountId: {AccountId}", email, accountId);
        return ErrorCode.None;
    }
}
