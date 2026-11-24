using System;
using System.Threading.Tasks;
using LoginServer.Application.Ports;
using LoginServer.Domain;
using Microsoft.Extensions.Logging;
using SharedPersistence;
using SqlKata.Execution;

namespace LoginServer.Infrastructure.Ops;

/// <summary>
/// GM 감사 로그를 Log DB에 남긴다. 게임 DB가 아니라 Log DB인 이유는 두 가지다 —
/// 감사 기록은 게임 트랜잭션과 함께 롤백되면 안 되고, 보존 기간이 게임 자료보다 훨씬 길다.
///
/// 게임 로그(GameEvent)와 달리 이쪽은 버리지 않고 동기로 쓴다. 운영 명령은 초당 수천 건이 아니고,
/// 남지 않은 GM 행위는 없었던 것과 같기 때문이다.
/// </summary>
public class OpsAuditRepository : IOpsAuditLog
{
    private readonly IRelationalConnectionFactory _connections;
    private readonly IDatabaseDialect _dialect;
    private readonly ILogger<OpsAuditRepository> _logger;

    public OpsAuditRepository(IRelationalConnectionFactory connections, IDatabaseDialect dialect,
        ILogger<OpsAuditRepository> logger)
    {
        _connections = connections;
        _dialect = dialect;
        _logger = logger;
    }

    public async Task<bool> WriteAsync(OpsAuditEntry entry)
    {
        try
        {
            using var writeLease = await DatabaseWriteGate.EnterAsync(_dialect.Provider);
            await using var connection = await _connections.OpenAsync("Log");
            using var db = _connections.CreateQueryFactory(connection);
            await db.Query("OpsAuditLog").InsertAsync(new
            {
                entry.OccurredAtUnixMs,
                entry.Actor,
                entry.Action,
                entry.TargetAccountId,
                entry.TargetCharacterId,
                entry.Reason,
                entry.Detail,
                entry.Result
            });

            return true;
        }
        catch (Exception e)
        {
            // 감사 기록에 실패해도 운영 명령 자체는 이미 나갔다. 서버 로그에라도 반드시 남긴다.
            _logger.LogError(e, "[OpsAuditRepository.Write] Actor: {Actor} Action: {Action} Target: {AccountId}/{CharacterId}",
                entry.Actor, entry.Action, entry.TargetAccountId, entry.TargetCharacterId);
            return false;
        }
    }
}
