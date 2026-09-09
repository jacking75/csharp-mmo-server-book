using System;
using System.Threading.Tasks;
using LoginServer.Application.Ports;
using LoginServer.Domain;
using Microsoft.Extensions.Logging;
using SharedPersistence;
using SqlKata.Execution;

namespace LoginServer.Infrastructure.Database;

/// <summary>
/// 계정 제재를 Account DB에 둔다(O05). Redis에 두지 않는 이유는 제재가 만료 전에 사라지면 안 되기 때문이다 —
/// Redis를 비우거나 재시작하면 정지된 계정이 조용히 풀린다.
/// </summary>
public class AccountSanctionRepository : IAccountSanctionRepository
{
    private const string Table = "AccountSanction";

    private readonly IRelationalConnectionFactory _connections;
    private readonly IDatabaseDialect _dialect;
    private readonly ILogger<AccountSanctionRepository> _logger;

    public AccountSanctionRepository(IRelationalConnectionFactory connections, IDatabaseDialect dialect,
        ILogger<AccountSanctionRepository> logger)
    {
        _connections = connections;
        _dialect = dialect;
        _logger = logger;
    }

    public async Task<AccountSanction> FindAsync(Int64 accountId)
    {
        try
        {
            await using var connection = await _connections.OpenAsync("Account");
            using var db = _connections.CreateQueryFactory(connection);
            return await db.Query(Table).Where("AccountId", accountId)
                .Select("AccountId", "Kind", "Reason", "IssuedBy", "IssuedAtUnixMs", "EndsAtUnixMs")
                .FirstOrDefaultAsync<AccountSanction>();
        }
        catch (Exception e)
        {
            // 조회가 실패했다고 로그인을 막지는 않는다. 막으면 DB 장애가 곧 전면 차단이 된다.
            _logger.LogError(e, "[AccountSanctionRepository.Find] AccountId: {AccountId}", accountId);
            return null;
        }
    }

    public async Task UpsertAsync(AccountSanction sanction)
    {
        using var writeLease = await DatabaseWriteGate.EnterAsync(_dialect.Provider);
        await using var connection = await _connections.OpenAsync("Account");
        using var db = _connections.CreateQueryFactory(connection);
        var values = new
        {
            sanction.Kind,
            sanction.Reason,
            sanction.IssuedBy,
            sanction.IssuedAtUnixMs,
            sanction.EndsAtUnixMs
        };
        var updated = await db.Query(Table).Where("AccountId", sanction.AccountId).UpdateAsync(values);
        if (updated == 0)
        {
            await db.Query(Table).InsertAsync(new
            {
                sanction.AccountId,
                sanction.Kind,
                sanction.Reason,
                sanction.IssuedBy,
                sanction.IssuedAtUnixMs,
                sanction.EndsAtUnixMs
            });
        }
    }

    public async Task RemoveAsync(Int64 accountId)
    {
        using var writeLease = await DatabaseWriteGate.EnterAsync(_dialect.Provider);
        await using var connection = await _connections.OpenAsync("Account");
        using var db = _connections.CreateQueryFactory(connection);
        await db.Query(Table).Where("AccountId", accountId).DeleteAsync();
    }
}
