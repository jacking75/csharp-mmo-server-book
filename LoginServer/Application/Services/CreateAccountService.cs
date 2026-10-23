using System;
using System.Threading.Tasks;
using LoginServer.Application.Ports;
using LoginServer.Domain;
using Microsoft.Extensions.Logging;
using SharedProtocol;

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
        // 비ASCII 금지는 예전 해시가 ASCII 인코딩을 쓰던 시절의 임시 방어였다.
        // S01에서 UTF-8 PBKDF2로 바꿨으므로 이제 어떤 문자든 그대로 해싱된다.
        var (errorCode, accountId) = await _accounts.CreateAccountAsync(email, password);
        if (errorCode != ErrorCode.None)
        {
            return errorCode;
        }

        _logger.LogInformation("[CreateAccount] Email: {Email}, AccountId: {AccountId}", LogMask.Fingerprint(email), accountId);
        return ErrorCode.None;
    }
}
