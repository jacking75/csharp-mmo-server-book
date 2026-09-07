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
                HashedPassword = hashingPassword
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
                .Select("AccountId", "HashedPassword", "SaltValue")
                .FirstOrDefaultAsync<Account>();

            if (account is null)
            {
                _logger.LogError("[AccountRepository.VerifyAccount] user not exist. Email: {Email}", email);
                return (ErrorCode.LoginFailUserNotExist, 0);
            }

            var hashingPassword = Security.MakeHashingPassWord(account.SaltValue, pw);
            if (account.HashedPassword != hashingPassword)
            {
                _logger.LogError("[AccountRepository.VerifyAccount] pw not match. Email: {Email}", email);
                return (ErrorCode.LoginFailPwNotMatch, 0);
            }

            return (ErrorCode.None, account.AccountId);
        }
        catch (Exception e)
        {
            _logger.LogError(e, "[AccountRepository.VerifyAccount] Email: {Email}", email);
            return (ErrorCode.LoginFailException, 0);
        }
    }

}
