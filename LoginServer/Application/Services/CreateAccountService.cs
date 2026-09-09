using System;
using System.Text;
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
        // Security.MakeHashingPassWord가 ASCII 인코딩을 쓰기 때문에 비ASCII 문자는 전부 '?'로 뭉개진다.
        // S01에서 알고리즘을 교체할 때까지 비ASCII를 가입 단계에서 막는다.
        if (!Ascii.IsValid(password))
        {
            return ErrorCode.CreateAccountFailNonAsciiPassword;
        }

        var (errorCode, accountId) = await _accounts.CreateAccountAsync(email, password);
        if (errorCode != ErrorCode.None)
        {
            return errorCode;
        }

        _logger.LogInformation("[CreateAccount] Email: {Email}, AccountId: {AccountId}", email, accountId);
        return ErrorCode.None;
    }
}
