using SharedProtocol;
using SharedWorld;

namespace DataPipeline;

/// <summary>
/// 기획 자료 한 벌. CSV를 읽어 담고, 표 사이의 참조가 맞는지까지 확인한다.
///
/// 확인이 도구의 존재 이유다. 값 하나가 잘못된 CSV를 그대로 DB에 넣으면 그 사실은
/// 몇 시간 뒤 게임 안에서 이상한 동작으로만 드러난다. 여기서 걸리면 줄 번호와 함께 즉시 알 수 있다.
/// </summary>
public sealed class GameDataSet
{
    public List<WorldRow> Worlds { get; } = [];
    public List<CharacterInfoRow> CharacterInfos { get; } = [];
    public List<LevelRow> Levels { get; } = [];
    public List<BasicLookRow> BasicLooks { get; } = [];
    public List<ItemTypeRow> ItemTypes { get; } = [];
    public List<ItemRow> Items { get; } = [];
    public List<ClassStatRow> ClassStats { get; } = [];
    public List<LevelExpRow> LevelExps { get; } = [];
    public List<NpcTypeRow> NpcTypes { get; } = [];
    public List<NpcDropRow> NpcDrops { get; } = [];
    public List<SkillRow> Skills { get; } = [];
    public List<QuestRow> Quests { get; } = [];
    public List<NpcSpawnRow> NpcSpawns { get; } = [];

    public static GameDataSet Load(string dataDirectory, ValidationReport report)
    {
        var data = new GameDataSet();
        var master = Path.Combine(dataDirectory, "master");
        var game = Path.Combine(dataDirectory, "game");

        Read(Path.Combine(master, "world.csv"), report, ["WorldId", "WorldName", "GatewayIp", "GatewayPort"],
            (table, row, line) => data.Worlds.Add(new WorldRow((int)table.Integer(row, "WorldId", line, report),
                table.Text(row, "WorldName"), table.Text(row, "GatewayIp"), table.Text(row, "GatewayPort"), line)));

        Read(Path.Combine(master, "character_info.csv"), report, ["Code", "Exp", "Level", "Hp", "Mp", "LocationX", "LocationY", "Gold"],
            (table, row, line) => data.CharacterInfos.Add(new CharacterInfoRow(
                (int)table.Integer(row, "Code", line, report), (int)table.Integer(row, "Exp", line, report),
                (int)table.Integer(row, "Level", line, report), (int)table.Integer(row, "Hp", line, report),
                (int)table.Integer(row, "Mp", line, report), (int)table.Integer(row, "LocationX", line, report),
                (int)table.Integer(row, "LocationY", line, report), table.Integer(row, "Gold", line, report))));

        Read(Path.Combine(master, "level.csv"), report, ["Code", "Level", "Attack", "Defence", "Hp", "Mp", "NeedExp"],
            (table, row, line) => data.Levels.Add(new LevelRow(
                (int)table.Integer(row, "Code", line, report), (int)table.Integer(row, "Level", line, report),
                (int)table.Integer(row, "Attack", line, report), (int)table.Integer(row, "Defence", line, report),
                (int)table.Integer(row, "Hp", line, report), (int)table.Integer(row, "Mp", line, report),
                table.Integer(row, "NeedExp", line, report))));

        Read(Path.Combine(master, "basic_look.csv"), report, ["Code", "Type", "Name"],
            (table, row, line) => data.BasicLooks.Add(new BasicLookRow(
                (int)table.Integer(row, "Code", line, report), (int)table.Integer(row, "Type", line, report), table.Text(row, "Name"), line)));

        Read(Path.Combine(master, "item_type.csv"), report, ["Code", "Type", "Name"],
            (table, row, line) => data.ItemTypes.Add(new ItemTypeRow(
                (int)table.Integer(row, "Code", line, report), (int)table.Integer(row, "Type", line, report), table.Text(row, "Name"), line)));

        Read(Path.Combine(master, "item.csv"), report,
            ["Code", "Type", "Name", "Hp", "Mp", "LimitLevel", "Attack", "Defence", "ImageNumber", "Rarity", "MaxStack", "Tradable", "Price"],
            (table, row, line) => data.Items.Add(new ItemRow(
                (int)table.Integer(row, "Code", line, report), table.Text(row, "Type"), table.Text(row, "Name"),
                (int)table.Integer(row, "Hp", line, report), (int)table.Integer(row, "Mp", line, report),
                (int)table.Integer(row, "LimitLevel", line, report), (int)table.Integer(row, "Attack", line, report),
                (int)table.Integer(row, "Defence", line, report), (int)table.Integer(row, "ImageNumber", line, report),
                (int)table.Integer(row, "Rarity", line, report), (int)table.Integer(row, "MaxStack", line, report),
                (int)table.Integer(row, "Tradable", line, report), line, (int)table.Integer(row, "Price", line, report))));

        Read(Path.Combine(master, "class_stat.csv"), report,
            ["ClassCode", "Level", "MaxHp", "Attack", "Defence", "MoveSpeed", "AttackRange", "AttackCooldownMs"],
            (table, row, line) => data.ClassStats.Add(new ClassStatRow(
                (int)table.Integer(row, "ClassCode", line, report), (int)table.Integer(row, "Level", line, report),
                (int)table.Integer(row, "MaxHp", line, report), (int)table.Integer(row, "Attack", line, report),
                (int)table.Integer(row, "Defence", line, report), table.Number(row, "MoveSpeed", line, report),
                table.Number(row, "AttackRange", line, report), (int)table.Integer(row, "AttackCooldownMs", line, report), line)));

        Read(Path.Combine(master, "level_exp.csv"), report, ["Level", "NeedExp"],
            (table, row, line) => data.LevelExps.Add(new LevelExpRow(
                (int)table.Integer(row, "Level", line, report), table.Integer(row, "NeedExp", line, report), line)));

        Read(Path.Combine(master, "npc_type.csv"), report,
            ["NpcTypeId", "Name", "MaxHp", "Attack", "Defence", "ExpReward", "GoldReward", "RespawnMs", "AttackCooldownMs"],
            (table, row, line) => data.NpcTypes.Add(new NpcTypeRow(
                (int)table.Integer(row, "NpcTypeId", line, report), table.Text(row, "Name"),
                (int)table.Integer(row, "MaxHp", line, report), (int)table.Integer(row, "Attack", line, report),
                (int)table.Integer(row, "Defence", line, report), (int)table.Integer(row, "ExpReward", line, report),
                (int)table.Integer(row, "GoldReward", line, report), (int)table.Integer(row, "RespawnMs", line, report),
                (int)table.Integer(row, "AttackCooldownMs", line, report), line)));

        Read(Path.Combine(master, "npc_drop.csv"), report, ["NpcTypeId", "ItemCode", "Permille"],
            (table, row, line) => data.NpcDrops.Add(new NpcDropRow(
                (int)table.Integer(row, "NpcTypeId", line, report), (int)table.Integer(row, "ItemCode", line, report),
                (int)table.Integer(row, "Permille", line, report), line)));

        Read(Path.Combine(master, "skill.csv"), report,
            ["SkillId", "Name", "ClassCode", "Kind", "Target", "Power", "RangePixels", "CooldownMs", "DurationMs",
             "BuffKind", "BuffValue", "RequiredLevel", "Enabled"],
            (table, row, line) => data.Skills.Add(new SkillRow(
                (int)table.Integer(row, "SkillId", line, report), table.Text(row, "Name"),
                (int)table.Integer(row, "ClassCode", line, report), (int)table.Integer(row, "Kind", line, report),
                (int)table.Integer(row, "Target", line, report), (int)table.Integer(row, "Power", line, report),
                table.Number(row, "RangePixels", line, report), (int)table.Integer(row, "CooldownMs", line, report),
                (int)table.Integer(row, "DurationMs", line, report), (int)table.Integer(row, "BuffKind", line, report),
                (int)table.Integer(row, "BuffValue", line, report), (int)table.Integer(row, "RequiredLevel", line, report),
                (int)table.Integer(row, "Enabled", line, report), line)));

        Read(Path.Combine(master, "quest.csv"), report,
            ["QuestId", "Name", "Kind", "TargetId", "TargetCount", "RequiredLevel", "RewardExp", "RewardGold", "RewardItemCode", "Enabled"],
            (table, row, line) => data.Quests.Add(new QuestRow(
                (int)table.Integer(row, "QuestId", line, report), table.Text(row, "Name"),
                (int)table.Integer(row, "Kind", line, report), (int)table.Integer(row, "TargetId", line, report),
                (int)table.Integer(row, "TargetCount", line, report), (int)table.Integer(row, "RequiredLevel", line, report),
                (int)table.Integer(row, "RewardExp", line, report), (int)table.Integer(row, "RewardGold", line, report),
                (int)table.Integer(row, "RewardItemCode", line, report), (int)table.Integer(row, "Enabled", line, report), line)));

        Read(Path.Combine(game, "npc_spawn.csv"), report,
            ["WorldId", "NpcId", "MapId", "NpcTypeId", "SpawnX", "SpawnY", "PatrolX", "PatrolY", "MoveSpeed"],
            (table, row, line) => data.NpcSpawns.Add(new NpcSpawnRow(
                (int)table.Integer(row, "WorldId", line, report), table.Integer(row, "NpcId", line, report),
                (int)table.Integer(row, "MapId", line, report), (int)table.Integer(row, "NpcTypeId", line, report),
                (float)table.Number(row, "SpawnX", line, report), (float)table.Number(row, "SpawnY", line, report),
                (float)table.Number(row, "PatrolX", line, report), (float)table.Number(row, "PatrolY", line, report),
                (float)table.Number(row, "MoveSpeed", line, report), line)));

        return data;
    }

    /// <summary>표 사이의 참조와 값 범위를 확인한다. 여기서 걸리는 것이 곧 "게임 안에서만 드러났을 버그"다.</summary>
    public void Validate(ValidationReport report)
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

        // class_stat 의 ClassCode 는 서버에서 byte 로 읽는다. 범위 밖 한 줄이 같이 읽는 표 네 개를 통째로 못 읽게 하므로 여기서 막는다.
        foreach (var stat in ClassStats)
        {
            if (stat.ClassCode is < 0 or > byte.MaxValue || !Enum.IsDefined((CharacterClassCode)stat.ClassCode))
                report.Error("class_stat.csv", stat.Line, $"ClassCode 는 직업 번호(0~2)여야 한다: {stat.ClassCode}");
            if (stat.Level < 1 || stat.MaxHp <= 0 || stat.Attack < 0 || stat.Defence < 0 || stat.AttackRange < 0 || stat.AttackCooldownMs <= 0)
                report.Error("class_stat.csv", stat.Line, $"Level·능력치·사거리·공격 간격이 잘못되었다: ClassCode {stat.ClassCode}, Level {stat.Level}");
            if (!(stat.MoveSpeed > 0 && stat.MoveSpeed <= MovementLimits.MaxSpeedPerSecond))
                report.Error("class_stat.csv", stat.Line, $"MoveSpeed 는 0 초과 {MovementLimits.MaxSpeedPerSecond} 이하여야 한다: {stat.MoveSpeed}");
        }

        var items = Items.Select(row => row.Code).ToHashSet();
        var npcTypes = NpcTypes.Select(row => row.NpcTypeId).ToHashSet();

        foreach (var look in BasicLooks.Where(look => look.Type == 3))
        {
            var item = Items.FirstOrDefault(item => item.Code == look.Code);
            if (item is null || item.Type != "BasicLook" || item.ImageNumber is < 0 or > 4)
                report.Error("basic_look.csv", look.Line, $"머리 외형 {look.Code}는 BasicLook 아이템과 0~4 그림 번호가 필요하다.");
        }

        foreach (var item in Items.Where(item => item.MaxStack < 1))
            report.Error("item.csv", item.Line, $"MaxStack 은 1 이상이어야 한다: {item.MaxStack}");

        foreach (var item in Items)
            if (item.Price < 0 || item.Tradable is < 0 or > 1 || item.LimitLevel < 1 || item.Attack < 0 || item.Defence < 0)
                report.Error("item.csv", item.Line, $"가격·레벨·능력치·거래 설정이 잘못되었다: {item.Code}");

        foreach (var skill in Skills)
        {
            var where = $"SkillId {skill.SkillId}";
            if (skill.ClassCode is < 0 or > byte.MaxValue || (skill.ClassCode != SkillData.AllClasses && !Enum.IsDefined((CharacterClassCode)skill.ClassCode)))
                report.Error("skill.csv", skill.Line, $"{where}: ClassCode 는 직업 번호(0~2) 또는 전체({SkillData.AllClasses})여야 한다: {skill.ClassCode}");
            if (skill.Kind is < 0 or > 2 || skill.Target is < 0 or > 1 || skill.BuffKind is < 0 or > 3 || skill.Enabled is < 0 or > 1)
                report.Error("skill.csv", skill.Line, $"{where}: Kind·Target·BuffKind·Enabled 가 정의된 값이 아니다.");
            if (skill.Power < 0 || skill.RangePixels < 0 || skill.CooldownMs < 0 || skill.DurationMs < 0 || skill.RequiredLevel < 1)
                report.Error("skill.csv", skill.Line, $"{where}: 위력·사거리·쿨다운·지속·필요 레벨이 잘못되었다.");
            if (skill.Kind == 0 && (skill.Target != 0 || skill.RangePixels <= 0))
                report.Error("skill.csv", skill.Line, $"{where}: 피해 스킬은 대상이 적이고 사거리가 있어야 한다.");
            if (skill.Kind == 2 && (skill.BuffKind == 0 || skill.DurationMs <= 0))
                report.Error("skill.csv", skill.Line, $"{where}: 버프 스킬은 BuffKind 와 지속 시간이 있어야 한다.");
            if (skill.BuffKind is >= 1 and <= 3 && (skill.BuffValue < 0 || skill.BuffValue > SkillBuffLimits.MaxPercent(skill.BuffKind)))
                report.Error("skill.csv", skill.Line, $"{where}: 버프 값이 0~{SkillBuffLimits.MaxPercent(skill.BuffKind)}% 를 벗어났다: {skill.BuffValue}");
        }

        foreach (var drop in NpcDrops)
        {
            if (!npcTypes.Contains(drop.NpcTypeId)) report.Error("npc_drop.csv", drop.Line, $"없는 NpcTypeId 다: {drop.NpcTypeId}");
            if (!items.Contains(drop.ItemCode)) report.Error("npc_drop.csv", drop.Line, $"없는 ItemCode 다: {drop.ItemCode}");
            if (drop.Permille is < 1 or > 1000) report.Error("npc_drop.csv", drop.Line, $"Permille 은 1~1000 이어야 한다: {drop.Permille}");
        }

        foreach (var npc in NpcTypes)
            if (npc.MaxHp <= 0 || npc.Attack < 0 || npc.Defence < 0 || npc.ExpReward < 0 || npc.GoldReward < 0 || npc.RespawnMs <= 0 || npc.AttackCooldownMs <= 0)
                report.Error("npc_type.csv", npc.Line, $"몬스터 능력치·보상·재생성 시간이 잘못되었다: {npc.NpcTypeId}");

        foreach (var quest in Quests)
        {
            if (quest.Kind != 0 || quest.RequiredLevel < 1 || quest.RewardExp < 0 || quest.RewardGold < 0 || quest.Enabled is < 0 or > 1)
                report.Error("quest.csv", quest.Line, $"퀘스트 종류·레벨·보상·활성 설정이 잘못되었다: {quest.QuestId}");
            if (quest.Kind == 0 && !npcTypes.Contains(quest.TargetId))
                report.Error("quest.csv", quest.Line, $"처치 대상 NpcTypeId 가 없다: {quest.TargetId}");
            if (quest.TargetCount < 1) report.Error("quest.csv", quest.Line, $"TargetCount 는 1 이상이어야 한다: {quest.TargetCount}");
            if (quest.RewardItemCode != 0 && !items.Contains(quest.RewardItemCode))
                report.Error("quest.csv", quest.Line, $"없는 보상 ItemCode 다: {quest.RewardItemCode}");
        }

        var serviceIds = new HashSet<int>();
        foreach (var mapId in MapCatalog.MapIds)
        {
            MapCatalog.TryGet(mapId, out var map);
            foreach (var service in map.Services)
            {
                if (!serviceIds.Add(service.Id)) report.Error("maps", 0, $"서비스 NPC ID가 중복되었다: {service.Id}");
                foreach (var code in service.Stock)
                    if (!Items.Any(item => item.Code == code && item.Tradable == 1 && item.Price > 0))
                        report.Error("maps", 0, $"NPC {service.Id}의 판매 품목 {code}가 없거나 판매 불가능하다.");
            }
            foreach (var portal in map.Portals)
                if (!MapCatalog.IsWalkable(portal.TargetMapId, portal.TargetX, portal.TargetY)
                    || !MapCatalog.IsWalkable(mapId, portal.X + portal.Width / 2, portal.Y + portal.Height / 2))
                    report.Error("maps", 0, $"맵 {mapId}의 포털 출발/도착이 이동 불가능하다.");
        }

        // NPC 배치가 걸을 수 없는 칸이면 그 NPC는 게임에 나오지 않는다. 맵 자료로 여기서 확인한다.
        foreach (var spawn in NpcSpawns)
        {
            if (!npcTypes.Contains(spawn.NpcTypeId)) report.Error("npc_spawn.csv", spawn.Line, $"없는 NpcTypeId 다: {spawn.NpcTypeId}");
            if (!(spawn.MoveSpeed > 0 && spawn.MoveSpeed <= MovementLimits.MaxSpeedPerSecond))
                report.Error("npc_spawn.csv", spawn.Line, $"MoveSpeed 는 0 초과 {MovementLimits.MaxSpeedPerSecond} 이하여야 한다: {spawn.MoveSpeed}");
            if (!MapCatalog.TryGet(spawn.MapId, out _)) { report.Error("npc_spawn.csv", spawn.Line, $"없는 MapId 다: {spawn.MapId}"); continue; }
            if (!MapCatalog.IsWalkable(spawn.MapId, spawn.SpawnX, spawn.SpawnY))
                report.Error("npc_spawn.csv", spawn.Line, $"Spawn 좌표가 걸을 수 없는 칸이다: ({spawn.SpawnX}, {spawn.SpawnY})");
            if (!MapCatalog.IsWalkable(spawn.MapId, spawn.PatrolX, spawn.PatrolY))
                report.Error("npc_spawn.csv", spawn.Line, $"Patrol 좌표가 걸을 수 없는 칸이다: ({spawn.PatrolX}, {spawn.PatrolY})");
        }

        if (CharacterInfos.Count != 1) report.Error("character_info.csv", 2, "정확히 한 줄이어야 한다.");
        if (Levels.Count != 1) report.Error("level.csv", 2, "정확히 한 줄이어야 한다.");
    }

    /// <summary>키가 겹치면 두 번째 줄부터 오류를 낸다. 줄 번호는 겹친 줄의 것이라 기획자가 바로 찾아 간다.</summary>
    private static void Unique(string file, IEnumerable<(long Key, int Line)> keys, ValidationReport report, Func<long, string>? describe = null)
    {
        var seen = new HashSet<long>();
        foreach (var (key, line) in keys)
            if (!seen.Add(key)) report.Error(file, line, $"기본 키가 겹친다: {describe?.Invoke(key) ?? key.ToString()}");
    }

    private static void Read(string path, ValidationReport report, string[] columns, Action<CsvTable, string[], int> read)
    {
        if (!File.Exists(path)) { report.Error(Path.GetFileName(path), 0, "파일이 없다."); return; }
        var table = CsvTable.Load(path, report);
        // 칸 이름이 틀렸으면 그 표의 줄마다 같은 오류가 반복될 뿐이므로 여기서 멈춘다. 헤더 오타 하나는 오류 한 건이어야 한다.
        if (!table.RequireColumns(report, columns)) return;
        for (var index = 0; index < table.Rows.Count; index++) read(table, table.Rows[index], table.LineOf(index));
    }
}

public sealed record WorldRow(int WorldId, string WorldName, string GatewayIp, string GatewayPort, int Line = 0);
public sealed record CharacterInfoRow(int Code, int Exp, int Level, int Hp, int Mp, int LocationX, int LocationY, long Gold);
public sealed record LevelRow(int Code, int Level, int Attack, int Defence, int Hp, int Mp, long NeedExp);
public sealed record BasicLookRow(int Code, int Type, string Name, int Line = 0);
public sealed record ItemTypeRow(int Code, int Type, string Name, int Line = 0);
public sealed record ItemRow(int Code, string Type, string Name, int Hp, int Mp, int LimitLevel, int Attack, int Defence,
    int ImageNumber, int Rarity, int MaxStack, int Tradable, int Line, int Price = 0);
public sealed record ClassStatRow(int ClassCode, int Level, int MaxHp, int Attack, int Defence, double MoveSpeed, double AttackRange, int AttackCooldownMs, int Line = 0);
public sealed record LevelExpRow(int Level, long NeedExp, int Line = 0);
public sealed record NpcTypeRow(int NpcTypeId, string Name, int MaxHp, int Attack, int Defence, int ExpReward, int GoldReward, int RespawnMs, int AttackCooldownMs, int Line = 0);
public sealed record NpcDropRow(int NpcTypeId, int ItemCode, int Permille, int Line);
public sealed record SkillRow(int SkillId, string Name, int ClassCode, int Kind, int Target, int Power, double RangePixels,
    int CooldownMs, int DurationMs, int BuffKind, int BuffValue, int RequiredLevel, int Enabled, int Line = 0);
public sealed record QuestRow(int QuestId, string Name, int Kind, int TargetId, int TargetCount, int RequiredLevel,
    int RewardExp, int RewardGold, int RewardItemCode, int Enabled, int Line);
public sealed record NpcSpawnRow(int WorldId, long NpcId, int MapId, int NpcTypeId, float SpawnX, float SpawnY,
    float PatrolX, float PatrolY, float MoveSpeed, int Line);
