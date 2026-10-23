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
public sealed class GameDataImporter(IRelationalConnectionFactory connections, IDatabaseDialect dialect)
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
            var masterConnection = await connections.OpenAsync("Master", token);
            targets.Add(("Master", masterConnection, await dialect.BeginWriteTransactionAsync(masterConnection, token)));
            foreach (var worldId in worldIds)
            {
                var worldConnection = await connections.OpenAsync($"GameWorld{worldId}", token);
                targets.Add(($"World {worldId}", worldConnection, await dialect.BeginWriteTransactionAsync(worldConnection, token)));
            }

            var master = await WriteMasterAsync(targets[0].Connection, targets[0].Transaction, data, token);
            var worldRows = new Dictionary<int, int>();
            var removedRows = master.Removed;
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

            var committed = new List<string>();
            foreach (var (name, _, transaction) in targets)
            {
                try { await transaction.CommitAsync(token); committed.Add(name); }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    throw new InvalidOperationException(
                        $"{name} 커밋에 실패했다. 이미 커밋된 곳: {(committed.Count == 0 ? "없음" : string.Join(", ", committed))}. 같은 자료로 다시 실행하면 수렴한다: {exception.Message}", exception);
                }
            }

            return new ImportSummary(master.Upserted, worldRows, removedRows);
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

    private async Task<ImportCounts> WriteMasterAsync(DbConnection connection, DbTransaction transaction, GameDataSet data, CancellationToken token)
    {
        var rows = 0;

        foreach (var world in data.Worlds)
            rows += await UpsertAsync(connection, transaction, "World", ["WorldId"],
                [("WorldId", world.WorldId), ("WorldName", world.WorldName), ("GateWayIp", world.GatewayIp), ("GateWayPort", world.GatewayPort)], token);

        foreach (var info in data.CharacterInfos)
            rows += await UpsertAsync(connection, transaction, "CharacterInfo", ["Code"],
                [("Code", info.Code), ("Exp", info.Exp), ("Level", info.Level), ("Hp", info.Hp), ("Mp", info.Mp),
                 ("LocationX", info.LocationX), ("LocationY", info.LocationY), ("Gold", info.Gold)], token);

        foreach (var level in data.Levels)
            rows += await UpsertAsync(connection, transaction, "Level", ["Code"],
                [("Code", level.Code), ("Level", level.Level), ("Attack", level.Attack), ("Defence", level.Defence),
                 ("Hp", level.Hp), ("Mp", level.Mp), ("NeedExp", level.NeedExp)], token);

        foreach (var look in data.BasicLooks)
            rows += await UpsertAsync(connection, transaction, "CharacterBasicLook", ["Code"],
                [("Code", look.Code), ("Type", look.Type), ("Name", look.Name)], token);

        foreach (var itemType in data.ItemTypes)
            rows += await UpsertAsync(connection, transaction, "ItemType", ["Code"],
                [("Code", itemType.Code), ("Type", itemType.Type), ("Name", itemType.Name)], token);

        foreach (var item in data.Items)
            rows += await UpsertAsync(connection, transaction, "Item", ["Code"],
                [("Code", item.Code), ("Type", item.Type), ("Name", item.Name), ("Hp", item.Hp), ("Mp", item.Mp),
                 ("Tradable", item.Tradable), ("Price", item.Price), ("LimitLevel", item.LimitLevel), ("Attack", item.Attack),
                 ("Defence", item.Defence), ("ImageNumber", item.ImageNumber), ("Rarity", item.Rarity), ("MaxStack", item.MaxStack)], token);

        foreach (var stat in data.ClassStats)
            rows += await UpsertAsync(connection, transaction, "ClassStat", ["ClassCode", "Level"],
                [("ClassCode", stat.ClassCode), ("Level", stat.Level), ("MaxHp", stat.MaxHp), ("Attack", stat.Attack),
                 ("Defence", stat.Defence), ("MoveSpeed", stat.MoveSpeed), ("AttackRange", stat.AttackRange),
                 ("AttackCooldownMs", stat.AttackCooldownMs)], token);

        foreach (var level in data.LevelExps)
            rows += await UpsertAsync(connection, transaction, "LevelExp", ["Level"],
                [("Level", level.Level), ("NeedExp", level.NeedExp)], token);

        foreach (var npc in data.NpcTypes)
            rows += await UpsertAsync(connection, transaction, "NpcType", ["NpcTypeId"],
                [("NpcTypeId", npc.NpcTypeId), ("Name", npc.Name), ("MaxHp", npc.MaxHp), ("Attack", npc.Attack),
                 ("Defence", npc.Defence), ("ExpReward", npc.ExpReward), ("GoldReward", npc.GoldReward),
                 ("RespawnMs", npc.RespawnMs), ("AttackCooldownMs", npc.AttackCooldownMs)], token);

        foreach (var drop in data.NpcDrops)
            rows += await UpsertAsync(connection, transaction, "NpcDrop", ["NpcTypeId", "ItemCode"],
                [("NpcTypeId", drop.NpcTypeId), ("ItemCode", drop.ItemCode), ("Permille", drop.Permille)], token);

        foreach (var skill in data.Skills)
            rows += await UpsertAsync(connection, transaction, "Skill", ["SkillId"],
                [("SkillId", skill.SkillId), ("Name", skill.Name), ("ClassCode", skill.ClassCode), ("Kind", skill.Kind),
                 ("Target", skill.Target), ("Power", skill.Power), ("RangePixels", skill.RangePixels),
                 ("CooldownMs", skill.CooldownMs), ("DurationMs", skill.DurationMs), ("BuffKind", skill.BuffKind),
                 ("BuffValue", skill.BuffValue), ("RequiredLevel", skill.RequiredLevel), ("Enabled", skill.Enabled)], token);

        foreach (var quest in data.Quests)
            rows += await UpsertAsync(connection, transaction, "Quest", ["QuestId"],
                [("QuestId", quest.QuestId), ("Name", quest.Name), ("Kind", quest.Kind), ("TargetId", quest.TargetId),
                 ("TargetCount", quest.TargetCount), ("RequiredLevel", quest.RequiredLevel), ("RewardExp", quest.RewardExp),
                 ("RewardGold", quest.RewardGold), ("RewardItemCode", quest.RewardItemCode), ("Enabled", quest.Enabled)], token);

        // CSV 에서 지운 드롭 줄은 DB 에서도 지운다. NpcDrop 은 다른 표나 캐릭터 자료가 참조하지 않으므로 지워도 깨지는 것이 없다.
        // 지우지 않으면 슬라임이 CSV 에 없는 아이템을 영원히 떨어뜨리고, Permille 최소가 1이라 끌 방법도 없다.
        var removed = await RemoveAbsentAsync(connection, transaction, "NpcDrop", ["NpcTypeId", "ItemCode"],
            data.NpcDrops.Select(drop => new long[] { drop.NpcTypeId, drop.ItemCode }), token);
        return new ImportCounts(rows, removed);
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

    private async Task<ImportCounts> WriteWorldAsync(DbConnection connection, DbTransaction transaction, GameDataSet data, int worldId, CancellationToken token)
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

        // CSV 에서 지운 배치는 행을 지우지 않고 끈다(Enabled=0). NpcState 가 이 행을 참조하므로 지우지 않는다.
        var inCsv = spawns.Select(spawn => spawn.NpcId).ToHashSet();
        var removed = 0;
        foreach (var key in await ReadKeysAsync(connection, transaction, "NpcSpawn", ["NpcId"], true, token))
            if (!inCsv.Contains(key[0]))
                removed += await ExecuteAsync(connection, transaction,
                    $"UPDATE {Q("NpcSpawn")} SET {Q("Enabled")}=0 WHERE {Q("NpcId")}=@id", token, ("@id", key[0]));
        return new ImportCounts(rows, removed);
    }

    private async Task<int> RemoveAbsentAsync(DbConnection connection, DbTransaction transaction, string table, string[] keyColumns,
        IEnumerable<long[]> csvKeys, CancellationToken token)
    {
        var inCsv = csvKeys.Select(key => string.Join(',', key)).ToHashSet();
        var removed = 0;
        foreach (var key in await ReadKeysAsync(connection, transaction, table, keyColumns, false, token))
        {
            if (inCsv.Contains(string.Join(',', key))) continue;
            var where = string.Join(" AND ", keyColumns.Select((column, index) => $"{Q(column)}=@k{index}"));
            removed += await ExecuteAsync(connection, transaction, $"DELETE FROM {Q(table)} WHERE {where}", token,
                [.. key.Select((value, index) => ($"@k{index}", (object)value))]);
        }

        return removed;
    }

    private async Task<List<long[]>> ReadKeysAsync(DbConnection connection, DbTransaction transaction, string table, string[] keyColumns,
        bool onlyEnabled, CancellationToken token)
    {
        var columns = string.Join(",", keyColumns.Select(Q));
        var filter = !onlyEnabled ? string.Empty : $" WHERE {Q("Enabled")}=1";
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"SELECT {columns} FROM {Q(table)}{filter}";
        var keys = new List<long[]>();
        await using var reader = await command.ExecuteReaderAsync(token);
        while (await reader.ReadAsync(token))
            keys.Add([.. keyColumns.Select((_, index) => Convert.ToInt64(reader.GetValue(index)))]);
        return keys;
    }

    private string Q(string identifier) => dialect.QuoteIdentifier(identifier);

    // 세 provider 모두에서 도는 upsert. MERGE·ON CONFLICT 는 문법이 갈라지므로 UPDATE 후 없으면 INSERT 로 한다.
    // 파이프라인은 배포 때만 도는 도구라 왕복 두 번의 비용이 문제되지 않는다.
    private async Task<int> UpsertAsync(DbConnection connection, DbTransaction transaction, string table,
        string[] keys, (string Column, object Value)[] values, CancellationToken token)
    {
        var updates = values.Where(value => !keys.Contains(value.Column)).ToArray();
        var where = string.Join(" AND ", keys.Select(key => $"{dialect.QuoteIdentifier(key)}=@{key}"));
        if (updates.Length > 0)
        {
            var set = string.Join(",", updates.Select(value => $"{dialect.QuoteIdentifier(value.Column)}=@{value.Column}"));
            var updated = await ExecuteAsync(connection, transaction,
                $"UPDATE {dialect.QuoteIdentifier(table)} SET {set} WHERE {where}", token,
                [.. values.Select(value => ($"@{value.Column}", value.Value))]);
            if (updated > 0) return updated;
        }

        var columns = string.Join(",", values.Select(value => dialect.QuoteIdentifier(value.Column)));
        var parameters = string.Join(",", values.Select(value => $"@{value.Column}"));
        return await ExecuteAsync(connection, transaction,
            $"INSERT INTO {dialect.QuoteIdentifier(table)} ({columns}) SELECT {parameters}"
            + $" WHERE NOT EXISTS (SELECT 1 FROM {dialect.QuoteIdentifier(table)} WHERE {where})", token,
            [.. values.Select(value => ($"@{value.Column}", value.Value))]);
    }

    private static async Task<int> ExecuteAsync(DbConnection connection, DbTransaction transaction, string sql,
        CancellationToken token, params (string Name, object Value)[] parameters)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            var parameter = command.CreateParameter();
            parameter.ParameterName = name;
            parameter.Value = value;
            command.Parameters.Add(parameter);
        }

        return await command.ExecuteNonQueryAsync(token);
    }
}

/// <summary>한 DB 에 쓴 결과. Upserted 는 덮어쓰거나 새로 넣은 행, Removed 는 CSV 에서 없어져 지우거나 끈 행이다.</summary>
public readonly record struct ImportCounts(int Upserted, int Removed);

/// <summary><see cref="GameDataImporter.ImportAllAsync"/> 의 결과.</summary>
public sealed record ImportSummary(int MasterRows, IReadOnlyDictionary<int, int> WorldRows, int RemovedRows);
