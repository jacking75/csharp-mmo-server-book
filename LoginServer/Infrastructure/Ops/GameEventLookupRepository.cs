using System;
using System.Linq;
using System.Threading.Tasks;
using LoginServer.Application.Ports;
using SharedPersistence;
using SharedProtocol;
using SqlKata.Execution;

namespace LoginServer.Infrastructure.Ops;

/// <summary>
/// 게임 로그 한 줄을 되짚는다(P12). 아이템 복구가 근거로 삼는 자리다.
///
/// 운영자가 말한 대로 지급하는 대신 <b>잃은 기록이 있어야만</b> 복구하는 이유는 하나다 —
/// 근거 없는 지급 경로는 시간이 지나면 아이템 복사 통로가 된다. 근거를 요구하면 그 경로가 막힌다.
/// </summary>
public sealed class GameEventLookupRepository(IRelationalConnectionFactory connections) : IGameEventLookup
{
    public async Task<GameEventRecord> FindAsync(Int64 eventId)
    {
        await using var connection = await connections.OpenAsync("Log");
        using var db = connections.CreateQueryFactory(connection);
        return (await db.Query("GameEvent").Where("EventId", eventId).GetAsync<GameEventRecord>()).FirstOrDefault();
    }
}
