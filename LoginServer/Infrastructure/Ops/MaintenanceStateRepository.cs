using System;
using System.Text.Json;
using System.Threading.Tasks;
using LoginServer.Domain;
using SharedPersistence;
using SqlKata.Execution;

namespace LoginServer.Infrastructure.Ops;

/// <summary>
/// 점검 상태의 원본. Account DB의 <c>MaintenanceState</c> 표 한 줄(<c>Id = 1</c>)에 JSON으로 둔다.
///
/// Redis는 로그인이 읽는 빠른 사본일 뿐이다. Redis를 영속화 없이 재시작하면 키가 사라지는데,
/// 원본이 여기 있으므로 <see cref="OpsRedisStore"/>가 읽을 때 되살린다 — 운영자가 켠 적 없는 서비스 개방이 없다.
/// </summary>
public class MaintenanceStateRepository(IRelationalConnectionFactory connections, IDatabaseDialect dialect)
{
    private const string Table = "MaintenanceState";
    private const int SingleRowId = 1;

    /// <summary>저장된 상태. 한 번도 저장한 적이 없으면 null이다(= 점검을 켠 적 없다).</summary>
    public async Task<MaintenanceState> ReadAsync()
    {
        await using var connection = await connections.OpenAsync("Account");
        using var db = connections.CreateQueryFactory(connection);
        var json = await db.Query(Table).Where("Id", SingleRowId).Select("StateJson").FirstOrDefaultAsync<string>();
        return json is null ? null : JsonSerializer.Deserialize<MaintenanceState>(json) ?? new MaintenanceState();
    }

    public async Task SaveAsync(MaintenanceState state)
    {
        using var writeLease = await DatabaseWriteGate.EnterAsync(dialect.Provider);
        await using var connection = await connections.OpenAsync("Account");
        using var db = connections.CreateQueryFactory(connection);
        var values = new
        {
            StateJson = JsonSerializer.Serialize(state),
            UpdatedAtUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
        };

        var updated = await db.Query(Table).Where("Id", SingleRowId).UpdateAsync(values);
        if (updated == 0)
        {
            await db.Query(Table).InsertAsync(new { Id = SingleRowId, values.StateJson, values.UpdatedAtUnixMs });
        }
    }
}
