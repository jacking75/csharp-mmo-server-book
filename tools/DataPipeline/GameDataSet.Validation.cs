using SharedProtocol;
using SharedWorld;

namespace DataPipeline;

// 읽어 들인 표 사이의 참조와 값 범위를 확인하는 부분.
public sealed partial class GameDataSet
{
    /// <summary>표 사이의 참조와 값 범위를 확인한다. 여기서 걸리는 것이 곧 "게임 안에서만 드러났을 버그"다.</summary>
    public void Validate(ValidationReport report)
    {
        ValidateUniqueKeys(report);
        ValidateClassStats(report);

        var items = Items.Select(row => row.Code).ToHashSet();
        var npcTypes = NpcTypes.Select(row => row.NpcTypeId).ToHashSet();

        ValidateBasicLooks(report);
        ValidateItems(report);
        ValidateSkills(report);
        ValidateNpcDrops(report, items, npcTypes);
        ValidateNpcTypes(report);
        ValidateQuests(report, items, npcTypes);
        ValidateMaps(report);
        ValidateNpcSpawns(report, npcTypes);

        if (CharacterInfos.Count != 1)
        {
            report.Error("character_info.csv", 2, "정확히 한 줄이어야 한다.");
        }

        if (Levels.Count != 1)
        {
            report.Error("level.csv", 2, "정확히 한 줄이어야 한다.");
        }
    }

    private void ValidateUniqueKeys(ValidationReport report)
    {
        Unique("world.csv", Worlds.Select(row => ((long)row.WorldId, row.Line)), report);
        Unique("item.csv", Items.Select(row => ((long)row.Code, row.Line)), report);
        Unique("npc_type.csv", NpcTypes.Select(row => ((long)row.NpcTypeId, row.Line)), report);
        Unique("skill.csv", Skills.Select(row => ((long)row.SkillId, row.Line)), report);
        Unique("quest.csv", Quests.Select(row => ((long)row.QuestId, row.Line)), report);
        Unique("level_exp.csv", LevelExps.Select(row => ((long)row.Level, row.Line)), report);
        Unique("npc_spawn.csv", NpcSpawns.Select(row => (row.NpcId, row.Line)), report);

        // 복합 키는 두 칸을 한 값으로 합쳐 검사한다. 중복을 놔두면 뒤 줄이 앞 줄을 조용히 덮는다.
        Unique("class_stat.csv", ClassStats.Select(row => (((long)row.ClassCode << 32) | (uint)row.Level, row.Line)), report,
            key => $"ClassCode {key >> 32}, Level {key & 0xFFFFFFFF}");
        Unique("npc_drop.csv", NpcDrops.Select(row => (((long)row.NpcTypeId << 32) | (uint)row.ItemCode, row.Line)), report,
            key => $"NpcTypeId {key >> 32}, ItemCode {key & 0xFFFFFFFF}");
    }

    // class_stat 의 ClassCode 는 서버에서 byte 로 읽는다. 범위 밖 한 줄이 같이 읽는 표 네 개를 통째로 못 읽게 하므로 여기서 막는다.
    private void ValidateClassStats(ValidationReport report)
    {
        foreach (var stat in ClassStats)
        {
            if (stat.ClassCode is < 0 or > byte.MaxValue || !Enum.IsDefined((CharacterClassCode)stat.ClassCode))
            {
                report.Error("class_stat.csv", stat.Line, $"ClassCode 는 직업 번호(0~2)여야 한다: {stat.ClassCode}");
            }

            if (stat.Level < 1 || stat.MaxHp <= 0 || stat.Attack < 0 || stat.Defence < 0
                || stat.AttackRange < 0 || stat.AttackCooldownMs <= 0)
            {
                report.Error("class_stat.csv", stat.Line,
                    $"Level·능력치·사거리·공격 간격이 잘못되었다: ClassCode {stat.ClassCode}, Level {stat.Level}");
            }

            if (!(stat.MoveSpeed > 0 && stat.MoveSpeed <= MovementLimits.MaxSpeedPerSecond))
            {
                report.Error("class_stat.csv", stat.Line,
                    $"MoveSpeed 는 0 초과 {MovementLimits.MaxSpeedPerSecond} 이하여야 한다: {stat.MoveSpeed}");
            }
        }
    }

    private void ValidateBasicLooks(ValidationReport report)
    {
        foreach (var look in BasicLooks.Where(look => look.Type == 3))
        {
            var item = Items.FirstOrDefault(item => item.Code == look.Code);
            if (item is null || item.Type != "BasicLook" || item.ImageNumber is < 0 or > 4)
            {
                report.Error("basic_look.csv", look.Line, $"머리 외형 {look.Code}는 BasicLook 아이템과 0~4 그림 번호가 필요하다.");
            }
        }
    }

    private void ValidateItems(ValidationReport report)
    {
        foreach (var item in Items.Where(item => item.MaxStack < 1))
        {
            report.Error("item.csv", item.Line, $"MaxStack 은 1 이상이어야 한다: {item.MaxStack}");
        }

        foreach (var item in Items)
        {
            if (item.Price < 0 || item.Tradable is < 0 or > 1 || item.LimitLevel < 1 || item.Attack < 0 || item.Defence < 0)
            {
                report.Error("item.csv", item.Line, $"가격·레벨·능력치·거래 설정이 잘못되었다: {item.Code}");
            }
        }
    }

    private void ValidateSkills(ValidationReport report)
    {
        foreach (var skill in Skills)
        {
            var where = $"SkillId {skill.SkillId}";

            if (skill.ClassCode is < 0 or > byte.MaxValue
                || (skill.ClassCode != SkillData.AllClasses && !Enum.IsDefined((CharacterClassCode)skill.ClassCode)))
            {
                report.Error("skill.csv", skill.Line,
                    $"{where}: ClassCode 는 직업 번호(0~2) 또는 전체({SkillData.AllClasses})여야 한다: {skill.ClassCode}");
            }

            if (skill.Kind is < 0 or > 2 || skill.Target is < 0 or > 1 || skill.BuffKind is < 0 or > 3 || skill.Enabled is < 0 or > 1)
            {
                report.Error("skill.csv", skill.Line, $"{where}: Kind·Target·BuffKind·Enabled 가 정의된 값이 아니다.");
            }

            if (skill.Power < 0 || skill.RangePixels < 0 || skill.CooldownMs < 0 || skill.DurationMs < 0 || skill.RequiredLevel < 1)
            {
                report.Error("skill.csv", skill.Line, $"{where}: 위력·사거리·쿨다운·지속·필요 레벨이 잘못되었다.");
            }

            if (skill.Kind == 0 && (skill.Target != 0 || skill.RangePixels <= 0))
            {
                report.Error("skill.csv", skill.Line, $"{where}: 피해 스킬은 대상이 적이고 사거리가 있어야 한다.");
            }

            if (skill.Kind == 2 && (skill.BuffKind == 0 || skill.DurationMs <= 0))
            {
                report.Error("skill.csv", skill.Line, $"{where}: 버프 스킬은 BuffKind 와 지속 시간이 있어야 한다.");
            }

            if (skill.BuffKind is >= 1 and <= 3
                && (skill.BuffValue < 0 || skill.BuffValue > SkillBuffLimits.MaxPercent(skill.BuffKind)))
            {
                report.Error("skill.csv", skill.Line,
                    $"{where}: 버프 값이 0~{SkillBuffLimits.MaxPercent(skill.BuffKind)}% 를 벗어났다: {skill.BuffValue}");
            }
        }
    }

    private void ValidateNpcDrops(ValidationReport report, HashSet<int> items, HashSet<int> npcTypes)
    {
        foreach (var drop in NpcDrops)
        {
            if (!npcTypes.Contains(drop.NpcTypeId))
            {
                report.Error("npc_drop.csv", drop.Line, $"없는 NpcTypeId 다: {drop.NpcTypeId}");
            }

            if (!items.Contains(drop.ItemCode))
            {
                report.Error("npc_drop.csv", drop.Line, $"없는 ItemCode 다: {drop.ItemCode}");
            }

            if (drop.Permille is < 1 or > 1000)
            {
                report.Error("npc_drop.csv", drop.Line, $"Permille 은 1~1000 이어야 한다: {drop.Permille}");
            }
        }
    }

    private void ValidateNpcTypes(ValidationReport report)
    {
        foreach (var npc in NpcTypes)
        {
            if (npc.MaxHp <= 0 || npc.Attack < 0 || npc.Defence < 0 || npc.ExpReward < 0 || npc.GoldReward < 0
                || npc.RespawnMs <= 0 || npc.AttackCooldownMs <= 0)
            {
                report.Error("npc_type.csv", npc.Line, $"몬스터 능력치·보상·재생성 시간이 잘못되었다: {npc.NpcTypeId}");
            }
        }
    }

    private void ValidateQuests(ValidationReport report, HashSet<int> items, HashSet<int> npcTypes)
    {
        foreach (var quest in Quests)
        {
            if (quest.Kind != 0 || quest.RequiredLevel < 1 || quest.RewardExp < 0 || quest.RewardGold < 0
                || quest.Enabled is < 0 or > 1)
            {
                report.Error("quest.csv", quest.Line, $"퀘스트 종류·레벨·보상·활성 설정이 잘못되었다: {quest.QuestId}");
            }

            if (quest.Kind == 0 && !npcTypes.Contains(quest.TargetId))
            {
                report.Error("quest.csv", quest.Line, $"처치 대상 NpcTypeId 가 없다: {quest.TargetId}");
            }

            if (quest.TargetCount < 1)
            {
                report.Error("quest.csv", quest.Line, $"TargetCount 는 1 이상이어야 한다: {quest.TargetCount}");
            }

            if (quest.RewardItemCode != 0 && !items.Contains(quest.RewardItemCode))
            {
                report.Error("quest.csv", quest.Line, $"없는 보상 ItemCode 다: {quest.RewardItemCode}");
            }
        }
    }

    private void ValidateMaps(ValidationReport report)
    {
        var serviceIds = new HashSet<int>();
        foreach (var mapId in MapCatalog.MapIds)
        {
            MapCatalog.TryGet(mapId, out var map);

            foreach (var service in map.Services)
            {
                if (!serviceIds.Add(service.Id))
                {
                    report.Error("maps", 0, $"서비스 NPC ID가 중복되었다: {service.Id}");
                }

                foreach (var code in service.Stock)
                {
                    if (!Items.Any(item => item.Code == code && item.Tradable == 1 && item.Price > 0))
                    {
                        report.Error("maps", 0, $"NPC {service.Id}의 판매 품목 {code}가 없거나 판매 불가능하다.");
                    }
                }
            }

            foreach (var portal in map.Portals)
            {
                if (!MapCatalog.IsWalkable(portal.TargetMapId, portal.TargetX, portal.TargetY)
                    || !MapCatalog.IsWalkable(mapId, portal.X + portal.Width / 2, portal.Y + portal.Height / 2))
                {
                    report.Error("maps", 0, $"맵 {mapId}의 포털 출발/도착이 이동 불가능하다.");
                }
            }
        }
    }

    // NPC 배치가 걸을 수 없는 칸이면 그 NPC는 게임에 나오지 않는다. 맵 자료로 여기서 확인한다.
    private void ValidateNpcSpawns(ValidationReport report, HashSet<int> npcTypes)
    {
        foreach (var spawn in NpcSpawns)
        {
            if (!npcTypes.Contains(spawn.NpcTypeId))
            {
                report.Error("npc_spawn.csv", spawn.Line, $"없는 NpcTypeId 다: {spawn.NpcTypeId}");
            }

            if (!(spawn.MoveSpeed > 0 && spawn.MoveSpeed <= MovementLimits.MaxSpeedPerSecond))
            {
                report.Error("npc_spawn.csv", spawn.Line,
                    $"MoveSpeed 는 0 초과 {MovementLimits.MaxSpeedPerSecond} 이하여야 한다: {spawn.MoveSpeed}");
            }

            if (!MapCatalog.TryGet(spawn.MapId, out _))
            {
                report.Error("npc_spawn.csv", spawn.Line, $"없는 MapId 다: {spawn.MapId}");
                continue;
            }

            if (!MapCatalog.IsWalkable(spawn.MapId, spawn.SpawnX, spawn.SpawnY))
            {
                report.Error("npc_spawn.csv", spawn.Line, $"Spawn 좌표가 걸을 수 없는 칸이다: ({spawn.SpawnX}, {spawn.SpawnY})");
            }

            if (!MapCatalog.IsWalkable(spawn.MapId, spawn.PatrolX, spawn.PatrolY))
            {
                report.Error("npc_spawn.csv", spawn.Line, $"Patrol 좌표가 걸을 수 없는 칸이다: ({spawn.PatrolX}, {spawn.PatrolY})");
            }
        }
    }

    /// <summary>키가 겹치면 두 번째 줄부터 오류를 낸다. 줄 번호는 겹친 줄의 것이라 기획자가 바로 찾아 간다.</summary>
    private static void Unique(string file, IEnumerable<(long Key, int Line)> keys, ValidationReport report,
        Func<long, string>? describe = null)
    {
        var seen = new HashSet<long>();
        foreach (var (key, line) in keys)
        {
            if (!seen.Add(key))
            {
                report.Error(file, line, $"기본 키가 겹친다: {describe?.Invoke(key) ?? key.ToString()}");
            }
        }
    }
}
