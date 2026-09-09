using System;
using System.Threading.Tasks;
using LoginServer.Application.Ports;
using LoginServer.Domain;
using Microsoft.Extensions.Logging;
using SqlKata.Execution;
using SharedPersistence;

namespace LoginServer.Infrastructure.Database;

public class AccountRepository : IAccountRepository
{
    private readonly IRelationalConnectionFactory _connections;
    private readonly IDatabaseDialect _dialect;
    private readonly ILogger<AccountRepository> _logger;

    public AccountRepository(IRelationalConnectionFactory connections, IDatabaseDialect dialect, ILogger<AccountRepository> logger)
    {
        _connections = connections;
        _dialect = dialect;
        _logger = logger;
    }

    public async Task<(ErrorCode ErrorCode, Int64 AccountId)> CreateAccountAsync(String email, String pw)
    {
        try
        {
            using var writeLease = await DatabaseWriteGate.EnterAsync(_dialect.Provider);
            var saltValue = Security.SaltString();
            var hashingPassword = Security.MakeHashingPassWord(saltValue, pw);

            await using var connection = await _connections.OpenAsync("Account");
            using var db = _connections.CreateQueryFactory(connection);
            var accountId = await db.Query("Account").InsertGetIdAsync<Int64>(new
            {
                Email = email,
                SaltValue = saltValue,
                HashedPassword = hashingPassword,
                HashAlgorithm = Security.Algorithm,
                HashParams = Security.HashParams,
                HashVersion = Security.HashVersion
            });

            return (ErrorCode.None, accountId);
        }
        catch (Exception e)
        {
            _logger.LogError(e, "[AccountRepository.CreateAccount] Email: {Email}", email);
            return (ErrorCode.CreateAccountFailException, 0);
        }
    }

    public async Task<(ErrorCode ErrorCode, Int64 AccountId)> VerifyAccount(String email, String pw)
    {
        try
        {
            await using var connection = await _connections.OpenAsync("Account");
            using var db = _connections.CreateQueryFactory(connection);
            var account = await db.Query("Account")
                .Where("Email", email)
                .Select("AccountId", "HashedPassword", "SaltValue", "HashAlgorithm", "HashParams", "HashVersion")
                .FirstOrDefaultAsync<Account>();

            if (account is null)
            {
                _logger.LogError("[AccountRepository.VerifyAccount] user not exist. Email: {Email}", email);
                return (ErrorCode.LoginFailUserNotExist, 0);
            }

            // 저장된 행이 말하는 방식으로 확인한다. 예전 계정은 예전 방식으로 맞춰 보고,
            // 맞으면 그 자리에서 새 방식으로 다시 저장한다 — 사용자에게 재가입을 요구하지 않는다(S01).
            var legacy = account.HashVersion <= Security.LegacyHashVersion;
            var candidate = legacy
                ? Security.MakeLegacyHashingPassWord(account.SaltValue, pw)
                : Security.MakeHashingPassWord(account.SaltValue, pw);

            if (!Security.HashesEqual(account.HashedPassword, candidate))
            {
                _logger.LogError("[AccountRepository.VerifyAccount] pw not match. Email: {Email}", email);
                return (ErrorCode.LoginFailPwNotMatch, 0);
            }

            if (legacy) await UpgradeHashAsync(email, pw);
            return (ErrorCode.None, account.AccountId);
        }
        catch (Exception e)
        {
            _logger.LogError(e, "[AccountRepository.VerifyAccount] Email: {Email}", email);
            return (ErrorCode.LoginFailException, 0);
        }
    }

    /// <summary>
    /// 로그인에 성공한 순간에만 평문 비밀번호를 알 수 있다. 그때가 옛 해시를 새 해시로 바꿔 둘 유일한 기회다.
    /// 실패해도 로그인 자체는 성공으로 둔다 — 다음 로그인에서 다시 시도된다.
    /// </summary>
    private async Task UpgradeHashAsync(String email, String pw)
    {
        try
        {
            using var writeLease = await DatabaseWriteGate.EnterAsync(_dialect.Provider);
            var saltValue = Security.SaltString();
            await using var connection = await _connections.OpenAsync("Account");
            using var db = _connections.CreateQueryFactory(connection);
            await db.Query("Account").Where("Email", email).UpdateAsync(new
            {
                SaltValue = saltValue,
                HashedPassword = Security.MakeHashingPassWord(saltValue, pw),
                HashAlgorithm = Security.Algorithm,
                HashParams = Security.HashParams,
                HashVersion = Security.HashVersion
            });
            _logger.LogInformation("[AccountRepository.UpgradeHash] Email: {Email}", email);
        }
        catch (Exception e)
        {
            _logger.LogWarning(e, "[AccountRepository.UpgradeHash] Email: {Email}", email);
        }
    }
}
