using System;
using System.Threading.Tasks;
using LoginServer.Application.Ports;
using LoginServer.Domain;
using Microsoft.Extensions.Logging;
using SqlKata.Execution;
using SharedPersistence;
using SharedProtocol;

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
            _logger.LogError(e, "[AccountRepository.CreateAccount] Email: {Email}", LogMask.Fingerprint(email));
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
                // 없는 계정도 있는 계정과 같은 PBKDF2 비용을 치르고 같은 코드(비밀번호 불일치)로 답한다.
                // 코드나 응답 시간으로 가입 여부를 알아내지 못하게 하기 위해서다.
                Security.MakeHashingPassWord(Security.AbsentAccountSalt, pw);
                _logger.LogWarning("[AccountRepository.VerifyAccount] user not exist. Email: {Email}", LogMask.Fingerprint(email));
                return (ErrorCode.LoginFailPwNotMatch, 0);
            }

            // 저장된 행이 말하는 방식으로 확인한다. 예전 계정은 예전 방식으로 맞춰 보고,
            // 맞으면 그 자리에서 새 방식으로 다시 저장한다 — 사용자에게 재가입을 요구하지 않는다.
            var legacy = account.HashVersion <= Security.LegacyHashVersion;
            var storedIterations = Security.ParseIterations(account.HashParams);
            if (!legacy && storedIterations == 0)
            {
                _logger.LogError("[AccountRepository.VerifyAccount] unreadable HashParams. AccountId: {AccountId}", account.AccountId);
                return (ErrorCode.LoginFailPwNotMatch, 0);
            }

            var candidate = legacy
                ? Security.MakeLegacyHashingPassWord(account.SaltValue, pw)
                : Security.MakeHashingPassWord(account.SaltValue, pw, storedIterations);

            if (!Security.HashesEqual(account.HashedPassword, candidate))
            {
                _logger.LogWarning("[AccountRepository.VerifyAccount] pw not match. Email: {Email}", LogMask.Fingerprint(email));
                return (ErrorCode.LoginFailPwNotMatch, 0);
            }

            // 예전 방식이거나 현재 정책보다 반복 횟수가 적은 해시는 이 로그인에서 새 정책으로 다시 저장한다.
            if (legacy || storedIterations < Security.Iterations)
            {
                await UpgradeHashAsync(email, pw);
            }

            return (ErrorCode.None, account.AccountId);
        }
        catch (Exception e)
        {
            _logger.LogError(e, "[AccountRepository.VerifyAccount] Email: {Email}", LogMask.Fingerprint(email));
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

            _logger.LogInformation("[AccountRepository.UpgradeHash] Email: {Email}", LogMask.Fingerprint(email));
        }
        catch (Exception e)
        {
            _logger.LogWarning(e, "[AccountRepository.UpgradeHash] Email: {Email}", LogMask.Fingerprint(email));
        }
    }
}
