using System.Data.Common;

using SharedPersistence;

namespace DataPipeline;

/// <summary>
/// 검증을 통과한 기획 자료를 DB에 반영한다(C07).
///
/// <b>덮어쓴다.</b> 예전 시딩은 "이미 있는 행은 건드리지 않는다"였다 — 개발 DB를 다시 만들 때
/// 운영자가 손으로 고친 값을 지키려는 규칙이었지만, 그 규칙이 있으면 기획자가 CSV 를 고쳐도
/// 서버에 반영되지 않는다. 파이프라인이 생긴 지금은 CSV 가 유일한 원본이고, 손으로 고친 값은
/// 다음 반영에서 사라지는 것이 맞다.
///
/// 지우지는 않는다. CSV 에서 없어진 행을 DB 에서 지우면 그 행을 참조하는 캐릭터 자료가 함께 깨진다.
/// 쓰지 않을 자료는 Enabled 를 0 으로 두는 것이 맞다.
/// </summary>
public sealed class GameDataImporter(IRelationalConnectionFactory connections, IDatabaseDialect dialect)
{
    /// <summary>Master DB에 반영한다. 반영한 행 수를 돌려준다.</summary>
    public async Task<int> ImportMasterAsync(GameDataSet data, CancellationToken token = default)
    {
        await using var connection = await connections.OpenAsync("Master", token);
        await using var transaction = await dialect.BeginWriteTransactionAsync(connection, token);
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
                 ("Tradable", item.Tradable), ("Price", Price(item)), ("LimitLevel", item.LimitLevel), ("Attack", item.Attack),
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

        await transaction.CommitAsync(token);
        return rows;
    }

    /// <summary>
    /// 한 월드의 Game DB에 NPC 배치를 반영한다. NpcState 행도 없으면 함께 만든다 —
    /// 배치만 있고 상태가 없으면 그 NPC는 아무 데도 나타나지 않는다.
    /// </summary>
    public async Task<int> ImportWorldAsync(GameDataSet data, string connectionName, int worldId, CancellationToken token = default)
    {
        await using var connection = await connections.OpenAsync(connectionName, token);
        await using var transaction = await dialect.BeginWriteTransactionAsync(connection, token);
        var rows = 0;
        foreach (var spawn in data.NpcSpawns.Where(spawn => spawn.WorldId == worldId))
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

        // NPC 소유권 lease 행은 월드마다 하나다. 없으면 만든다.
        await ExecuteAsync(connection, transaction,
            $"INSERT INTO {Q("NpcWorldLease")} ({Q("Id")},{Q("OwnerId")},{Q("OwnerEpoch")},{Q("LeaseExpiresAtUnixMs")})"
            + $" SELECT 1,NULL,0,NULL WHERE NOT EXISTS (SELECT 1 FROM {Q("NpcWorldLease")} WHERE {Q("Id")}=1)", token);

        await transaction.CommitAsync(token);
        return rows;
    }

    private string Q(string identifier) => dialect.QuoteIdentifier(identifier);

    /// <summary>
    /// 상점 판매가. 아이템 표에 가격 칸을 따로 두지 않고 등급·능력치에서 만든다 —
    /// 기획자가 아이템을 하나 더할 때마다 가격까지 손으로 정하지 않아도 되게.
    /// 값 자체보다 "가격 규칙이 한 곳에 있다"가 중요하다.
    /// </summary>
    private static int Price(ItemRow item)
        => item.Tradable == 0 ? 0 : Math.Max(1, (item.Attack + item.Defence) * 10 + item.Rarity * 50 + 10);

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
