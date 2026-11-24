using System.Data.Common;

using SharedPersistence;

namespace DataPipeline;

/// <summary>
/// 검증을 통과한 기획 자료를 DB에 반영한다.
///
/// <b>덮어쓴다.</b> 예전 시딩은 "이미 있는 행은 건드리지 않는다"였다 — 개발 DB를 다시 만들 때
/// 운영자가 손으로 고친 값을 지키려는 규칙이었지만, 그 규칙이 있으면 기획자가 CSV 를 고쳐도
/// 서버에 반영되지 않는다. 파이프라인이 생긴 지금은 CSV 가 유일한 원본이고, 손으로 고친 값은
/// 다음 반영에서 사라지는 것이 맞다.
///
/// 지우는 것은 참조하는 곳이 없는 NpcDrop 뿐이다. NPC 배치(NpcSpawn)는 Enabled=0 으로 끈다.
/// 나머지 표는 CSV 에서 없어진 행을 DB 에서 지우면 그 행을 참조하는 캐릭터 자료가 함께 깨지므로 지우지 않는다.
/// 쓰지 않을 자료는 Enabled 를 0 으로 둔다(Enabled 칸이 있는 표).
/// </summary>
public sealed partial class GameDataImporter(IRelationalConnectionFactory connections, IDatabaseDialect dialect)
{
    /// <summary>Master DB에 반영한다. 반영한 행 수를 돌려준다.</summary>
    public async Task<int> ImportMasterAsync(GameDataSet data, CancellationToken token = default)
    {
        await using var connection = await connections.OpenAsync("Master", token);
        await using var transaction = await dialect.BeginWriteTransactionAsync(connection, token);

        var counts = await WriteMasterAsync(connection, transaction, data, token);
        await transaction.CommitAsync(token);
        return counts.Upserted;
    }

    /// <summary>
    /// 한 월드의 Game DB에 NPC 배치를 반영한다. NpcState 행도 없으면 함께 만든다 —
    /// 배치만 있고 상태가 없으면 그 NPC는 아무 데도 나타나지 않는다.
    /// </summary>
    public async Task<int> ImportWorldAsync(GameDataSet data, string connectionName, int worldId, CancellationToken token = default)
    {
        await using var connection = await connections.OpenAsync(connectionName, token);
        await using var transaction = await dialect.BeginWriteTransactionAsync(connection, token);

        var counts = await WriteWorldAsync(connection, transaction, data, worldId, token);
        await transaction.CommitAsync(token);
        return counts.Upserted;
    }

    /// <summary>
    /// Master 와 모든 월드를 <b>한꺼번에</b> 반영한다. 모든 트랜잭션을 연 채로 쓰기를 끝내고 마지막에 차례로 커밋하므로,
    /// 어느 월드의 쓰기가 실패해도 아무것도 커밋되지 않는다. DB 가 서로 다른 서버에 있어 진짜 분산 트랜잭션은 아니다.
    /// 남는 틈은 커밋 단계 자체의 실패뿐이고, 그때는 어디까지 커밋됐는지를 예외 메시지에 적는다(같은 자료로 다시 실행하면 수렴한다).
    /// </summary>
    public async Task<ImportSummary> ImportAllAsync(GameDataSet data, CancellationToken token = default)
    {
        var worldIds = data.Worlds.Select(world => world.WorldId).ToArray();
        var targets = new List<(string Name, DbConnection Connection, DbTransaction Transaction)>();
        try
        {
            await OpenTargetsAsync(targets, worldIds, token);

            var master = await WriteMasterAsync(targets[0].Connection, targets[0].Transaction, data, token);
            var (worldRows, worldRemoved) = await WriteWorldsAsync(targets, data, worldIds, token);

            await CommitAllAsync(targets, token);
            return new ImportSummary(master.Upserted, worldRows, master.Removed + worldRemoved);
        }
        finally
        {
            // 커밋하지 못한 트랜잭션은 닫히며 롤백된다.
            foreach (var (_, connection, transaction) in targets)
            {
                await transaction.DisposeAsync();
                await connection.DisposeAsync();
            }
        }
    }

    // Master 를 첫째로, 그 뒤에 월드를 순서대로 연다. 연 것은 바로 targets 에 넣어 실패해도 호출 쪽이 닫게 한다.
    private async Task OpenTargetsAsync(List<(string Name, DbConnection Connection, DbTransaction Transaction)> targets,
        int[] worldIds, CancellationToken token)
    {
        var masterConnection = await connections.OpenAsync("Master", token);
        targets.Add(("Master", masterConnection, await dialect.BeginWriteTransactionAsync(masterConnection, token)));

        foreach (var worldId in worldIds)
        {
            var worldConnection = await connections.OpenAsync($"GameWorld{worldId}", token);
            targets.Add(($"World {worldId}", worldConnection, await dialect.BeginWriteTransactionAsync(worldConnection, token)));
        }
    }

    private async Task<(Dictionary<int, int> WorldRows, int Removed)> WriteWorldsAsync(
        List<(string Name, DbConnection Connection, DbTransaction Transaction)> targets,
        GameDataSet data, int[] worldIds, CancellationToken token)
    {
        var worldRows = new Dictionary<int, int>();
        var removedRows = 0;

        for (var index = 0; index < worldIds.Length; index++)
        {
            var (name, connection, transaction) = targets[index + 1];
            try
            {
                var world = await WriteWorldAsync(connection, transaction, data, worldIds[index], token);
                worldRows[worldIds[index]] = world.Upserted;
                removedRows += world.Removed;
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                throw new InvalidOperationException($"{name} 반영에 실패해 아무것도 반영하지 않았다: {exception.Message}", exception);
            }
        }

        return (worldRows, removedRows);
    }

    private static async Task CommitAllAsync(List<(string Name, DbConnection Connection, DbTransaction Transaction)> targets,
        CancellationToken token)
    {
        var committed = new List<string>();
        foreach (var (name, _, transaction) in targets)
        {
            try
            {
                await transaction.CommitAsync(token);
                committed.Add(name);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                throw new InvalidOperationException(
                    $"{name} 커밋에 실패했다. 이미 커밋된 곳: {(committed.Count == 0 ? "없음" : string.Join(", ", committed))}. "
                    + $"같은 자료로 다시 실행하면 수렴한다: {exception.Message}", exception);
            }
        }
    }
}

/// <summary>한 DB 에 쓴 결과. Upserted 는 덮어쓰거나 새로 넣은 행, Removed 는 CSV 에서 없어져 지우거나 끈 행이다.</summary>
public readonly record struct ImportCounts(int Upserted, int Removed);

/// <summary><see cref="GameDataImporter.ImportAllAsync"/> 의 결과.</summary>
public sealed record ImportSummary(int MasterRows, IReadOnlyDictionary<int, int> WorldRows, int RemovedRows);
