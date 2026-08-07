using System;
using System.Threading.Tasks;
using LoginServer.Application.Ports;
using LoginServer.Domain;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using MySqlConnector;
using SqlKata.Compilers;
using SqlKata.Execution;

namespace LoginServer.Infrastructure.Database;

public class AccountRepository : IAccountRepository
{
    private readonly DbConfig _dbConfig;
    private readonly ILogger<AccountRepository> _logger;
    private readonly Compiler _compiler = new MySqlCompiler();

    public AccountRepository(IOptions<DbConfig> dbConfig, ILogger<AccountRepository> logger)
    {
        _dbConfig = dbConfig.Value;
        _logger = logger;
    }

    public async Task<(ErrorCode ErrorCode, Int64 AccountId)> CreateAccountAsync(String email, String pw)
    {
        try
        {
            var saltValue = Security.SaltString();
            var hashingPassword = Security.MakeHashingPassWord(saltValue, pw);

            using var db = NewQueryFactory();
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
            using var db = NewQueryFactory();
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

    private QueryFactory NewQueryFactory()
    {
        return new QueryFactory(new MySqlConnection(_dbConfig.AccountDb), _compiler);
    }
}
