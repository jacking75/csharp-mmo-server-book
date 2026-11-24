using System.Data.Common;

namespace DataPipeline;

// Master DB(기획 자료 표)에 쓰는 부분.
public sealed partial class GameDataImporter
{
    private async Task<ImportCounts> WriteMasterAsync(DbConnection connection, DbTransaction transaction, GameDataSet data,
        CancellationToken token)
    {
        var rows = 0;
        rows += await UpsertWorldAndCharacterDefaultsAsync(connection, transaction, data, token);
        rows += await UpsertItemsAsync(connection, transaction, data, token);
        rows += await UpsertCombatAsync(connection, transaction, data, token);
        rows += await UpsertQuestsAsync(connection, transaction, data, token);

        // CSV 에서 지운 드롭 줄은 DB 에서도 지운다. NpcDrop 은 다른 표나 캐릭터 자료가 참조하지 않으므로 지워도 깨지는 것이 없다.
        // 지우지 않으면 슬라임이 CSV 에 없는 아이템을 영원히 떨어뜨리고, Permille 최소가 1이라 끌 방법도 없다.
        var removed = await RemoveAbsentAsync(connection, transaction, "NpcDrop", ["NpcTypeId", "ItemCode"],
            data.NpcDrops.Select(drop => new long[] { drop.NpcTypeId, drop.ItemCode }), token);
        return new ImportCounts(rows, removed);
    }

    private async Task<int> UpsertWorldAndCharacterDefaultsAsync(DbConnection connection, DbTransaction transaction,
        GameDataSet data, CancellationToken token)
    {
        var rows = 0;

        foreach (var world in data.Worlds)
        {
            rows += await UpsertAsync(connection, transaction, "World", ["WorldId"],
                [("WorldId", world.WorldId), ("WorldName", world.WorldName), ("GateWayIp", world.GatewayIp),
                 ("GateWayPort", world.GatewayPort)], token);
        }

        foreach (var info in data.CharacterInfos)
        {
            rows += await UpsertAsync(connection, transaction, "CharacterInfo", ["Code"],
                [("Code", info.Code), ("Exp", info.Exp), ("Level", info.Level), ("Hp", info.Hp), ("Mp", info.Mp),
                 ("LocationX", info.LocationX), ("LocationY", info.LocationY), ("Gold", info.Gold)], token);
        }

        foreach (var level in data.Levels)
        {
            rows += await UpsertAsync(connection, transaction, "Level", ["Code"],
                [("Code", level.Code), ("Level", level.Level), ("Attack", level.Attack), ("Defence", level.Defence),
                 ("Hp", level.Hp), ("Mp", level.Mp), ("NeedExp", level.NeedExp)], token);
        }

        foreach (var look in data.BasicLooks)
        {
            rows += await UpsertAsync(connection, transaction, "CharacterBasicLook", ["Code"],
                [("Code", look.Code), ("Type", look.Type), ("Name", look.Name)], token);
        }

        return rows;
    }

    private async Task<int> UpsertItemsAsync(DbConnection connection, DbTransaction transaction, GameDataSet data,
        CancellationToken token)
    {
        var rows = 0;

        foreach (var itemType in data.ItemTypes)
        {
            rows += await UpsertAsync(connection, transaction, "ItemType", ["Code"],
                [("Code", itemType.Code), ("Type", itemType.Type), ("Name", itemType.Name)], token);
        }

        foreach (var item in data.Items)
        {
            rows += await UpsertAsync(connection, transaction, "Item", ["Code"],
                [("Code", item.Code), ("Type", item.Type), ("Name", item.Name), ("Hp", item.Hp), ("Mp", item.Mp),
                 ("Tradable", item.Tradable), ("Price", item.Price), ("LimitLevel", item.LimitLevel), ("Attack", item.Attack),
                 ("Defence", item.Defence), ("ImageNumber", item.ImageNumber), ("Rarity", item.Rarity),
                 ("MaxStack", item.MaxStack)], token);
        }

        return rows;
    }

    private async Task<int> UpsertCombatAsync(DbConnection connection, DbTransaction transaction, GameDataSet data,
        CancellationToken token)
    {
        var rows = 0;

        foreach (var stat in data.ClassStats)
        {
            rows += await UpsertAsync(connection, transaction, "ClassStat", ["ClassCode", "Level"],
                [("ClassCode", stat.ClassCode), ("Level", stat.Level), ("MaxHp", stat.MaxHp), ("Attack", stat.Attack),
                 ("Defence", stat.Defence), ("MoveSpeed", stat.MoveSpeed), ("AttackRange", stat.AttackRange),
                 ("AttackCooldownMs", stat.AttackCooldownMs)], token);
        }

        foreach (var level in data.LevelExps)
        {
            rows += await UpsertAsync(connection, transaction, "LevelExp", ["Level"],
                [("Level", level.Level), ("NeedExp", level.NeedExp)], token);
        }

        foreach (var npc in data.NpcTypes)
        {
            rows += await UpsertAsync(connection, transaction, "NpcType", ["NpcTypeId"],
                [("NpcTypeId", npc.NpcTypeId), ("Name", npc.Name), ("MaxHp", npc.MaxHp), ("Attack", npc.Attack),
                 ("Defence", npc.Defence), ("ExpReward", npc.ExpReward), ("GoldReward", npc.GoldReward),
                 ("RespawnMs", npc.RespawnMs), ("AttackCooldownMs", npc.AttackCooldownMs)], token);
        }

        foreach (var drop in data.NpcDrops)
        {
            rows += await UpsertAsync(connection, transaction, "NpcDrop", ["NpcTypeId", "ItemCode"],
                [("NpcTypeId", drop.NpcTypeId), ("ItemCode", drop.ItemCode), ("Permille", drop.Permille)], token);
        }

        foreach (var skill in data.Skills)
        {
            rows += await UpsertAsync(connection, transaction, "Skill", ["SkillId"],
                [("SkillId", skill.SkillId), ("Name", skill.Name), ("ClassCode", skill.ClassCode), ("Kind", skill.Kind),
                 ("Target", skill.Target), ("Power", skill.Power), ("RangePixels", skill.RangePixels),
                 ("CooldownMs", skill.CooldownMs), ("DurationMs", skill.DurationMs), ("BuffKind", skill.BuffKind),
                 ("BuffValue", skill.BuffValue), ("RequiredLevel", skill.RequiredLevel), ("Enabled", skill.Enabled)], token);
        }

        return rows;
    }

    private async Task<int> UpsertQuestsAsync(DbConnection connection, DbTransaction transaction, GameDataSet data,
        CancellationToken token)
    {
        var rows = 0;

        foreach (var quest in data.Quests)
        {
            rows += await UpsertAsync(connection, transaction, "Quest", ["QuestId"],
                [("QuestId", quest.QuestId), ("Name", quest.Name), ("Kind", quest.Kind), ("TargetId", quest.TargetId),
                 ("TargetCount", quest.TargetCount), ("RequiredLevel", quest.RequiredLevel), ("RewardExp", quest.RewardExp),
                 ("RewardGold", quest.RewardGold), ("RewardItemCode", quest.RewardItemCode), ("Enabled", quest.Enabled)], token);
        }

        return rows;
    }
}
