using System.Data.Common;

namespace DataPipeline;

// 월드별 Game DB(NPC 배치)에 쓰는 부분.
public sealed partial class GameDataImporter
{
    private async Task<ImportCounts> WriteWorldAsync(DbConnection connection, DbTransaction transaction, GameDataSet data,
        int worldId, CancellationToken token)
    {
        var rows = 0;
        var spawns = data.NpcSpawns.Where(spawn => spawn.WorldId == worldId).ToArray();

        foreach (var spawn in spawns)
        {
            rows += await UpsertAsync(connection, transaction, "NpcSpawn", ["NpcId"],
                [("NpcId", spawn.NpcId), ("MapId", spawn.MapId), ("NpcTypeId", spawn.NpcTypeId),
                 ("SpawnX", spawn.SpawnX), ("SpawnY", spawn.SpawnY), ("PatrolX", spawn.PatrolX), ("PatrolY", spawn.PatrolY),
                 ("MoveSpeed", spawn.MoveSpeed), ("Enabled", 1)], token);

            // NpcState 는 진행 중인 위치라 덮어쓰지 않는다. 없을 때만 만든다.
            // PostgreSQL 은 인용하지 않은 식별자를 소문자로 접으므로 표·칸 이름을 모두 인용한다.
            await ExecuteAsync(connection, transaction,
                $"INSERT INTO {Q("NpcState")} ({Q("NpcId")},{Q("PositionX")},{Q("PositionY")},{Q("PatrolTarget")},{Q("StateVersion")})"
                + $" SELECT @id,@x,@y,0,0 WHERE NOT EXISTS (SELECT 1 FROM {Q("NpcState")} WHERE {Q("NpcId")}=@id)", token,
                ("@id", spawn.NpcId), ("@x", spawn.SpawnX), ("@y", spawn.SpawnY));
        }

        var removed = await DisableAbsentSpawnsAsync(connection, transaction, spawns, token);
        return new ImportCounts(rows, removed);
    }

    // CSV 에서 지운 배치는 행을 지우지 않고 끈다(Enabled=0). NpcState 가 이 행을 참조하므로 지우지 않는다.
    private async Task<int> DisableAbsentSpawnsAsync(DbConnection connection, DbTransaction transaction, NpcSpawnRow[] spawns,
        CancellationToken token)
    {
        var inCsv = spawns.Select(spawn => spawn.NpcId).ToHashSet();
        var removed = 0;

        foreach (var key in await ReadKeysAsync(connection, transaction, "NpcSpawn", ["NpcId"], true, token))
        {
            if (!inCsv.Contains(key[0]))
            {
                removed += await ExecuteAsync(connection, transaction,
                    $"UPDATE {Q("NpcSpawn")} SET {Q("Enabled")}=0 WHERE {Q("NpcId")}=@id", token, ("@id", key[0]));
            }
        }

        return removed;
    }
}
