namespace DataPipeline;

/// <summary>
/// 기획 자료 한 벌. CSV를 읽어 담고, 표 사이의 참조가 맞는지까지 확인한다.
///
/// 확인이 도구의 존재 이유다. 값 하나가 잘못된 CSV를 그대로 DB에 넣으면 그 사실은
/// 몇 시간 뒤 게임 안에서 이상한 동작으로만 드러난다. 여기서 걸리면 줄 번호와 함께 즉시 알 수 있다.
/// </summary>
public sealed partial class GameDataSet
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

        data.ReadWorlds(Path.Combine(master, "world.csv"), report);
        data.ReadCharacterInfos(Path.Combine(master, "character_info.csv"), report);
        data.ReadLevels(Path.Combine(master, "level.csv"), report);
        data.ReadBasicLooks(Path.Combine(master, "basic_look.csv"), report);
        data.ReadItemTypes(Path.Combine(master, "item_type.csv"), report);
        data.ReadItems(Path.Combine(master, "item.csv"), report);
        data.ReadClassStats(Path.Combine(master, "class_stat.csv"), report);
        data.ReadLevelExps(Path.Combine(master, "level_exp.csv"), report);
        data.ReadNpcTypes(Path.Combine(master, "npc_type.csv"), report);
        data.ReadNpcDrops(Path.Combine(master, "npc_drop.csv"), report);
        data.ReadSkills(Path.Combine(master, "skill.csv"), report);
        data.ReadQuests(Path.Combine(master, "quest.csv"), report);
        data.ReadNpcSpawns(Path.Combine(game, "npc_spawn.csv"), report);

        return data;
    }

    private void ReadWorlds(string path, ValidationReport report)
        => Read(path, report, ["WorldId", "WorldName", "GatewayIp", "GatewayPort"],
            (table, row, line) => Worlds.Add(new WorldRow((int)table.Integer(row, "WorldId", line, report),
                table.Text(row, "WorldName"), table.Text(row, "GatewayIp"), table.Text(row, "GatewayPort"), line)));

    private void ReadCharacterInfos(string path, ValidationReport report)
        => Read(path, report, ["Code", "Exp", "Level", "Hp", "Mp", "LocationX", "LocationY", "Gold"],
            (table, row, line) => CharacterInfos.Add(new CharacterInfoRow(
                (int)table.Integer(row, "Code", line, report), (int)table.Integer(row, "Exp", line, report),
                (int)table.Integer(row, "Level", line, report), (int)table.Integer(row, "Hp", line, report),
                (int)table.Integer(row, "Mp", line, report), (int)table.Integer(row, "LocationX", line, report),
                (int)table.Integer(row, "LocationY", line, report), table.Integer(row, "Gold", line, report))));

    private void ReadLevels(string path, ValidationReport report)
        => Read(path, report, ["Code", "Level", "Attack", "Defence", "Hp", "Mp", "NeedExp"],
            (table, row, line) => Levels.Add(new LevelRow(
                (int)table.Integer(row, "Code", line, report), (int)table.Integer(row, "Level", line, report),
                (int)table.Integer(row, "Attack", line, report), (int)table.Integer(row, "Defence", line, report),
                (int)table.Integer(row, "Hp", line, report), (int)table.Integer(row, "Mp", line, report),
                table.Integer(row, "NeedExp", line, report))));

    private void ReadBasicLooks(string path, ValidationReport report)
        => Read(path, report, ["Code", "Type", "Name"],
            (table, row, line) => BasicLooks.Add(new BasicLookRow(
                (int)table.Integer(row, "Code", line, report), (int)table.Integer(row, "Type", line, report),
                table.Text(row, "Name"), line)));

    private void ReadItemTypes(string path, ValidationReport report)
        => Read(path, report, ["Code", "Type", "Name"],
            (table, row, line) => ItemTypes.Add(new ItemTypeRow(
                (int)table.Integer(row, "Code", line, report), (int)table.Integer(row, "Type", line, report),
                table.Text(row, "Name"), line)));

    private void ReadItems(string path, ValidationReport report)
        => Read(path, report,
            ["Code", "Type", "Name", "Hp", "Mp", "LimitLevel", "Attack", "Defence", "ImageNumber", "Rarity", "MaxStack",
             "Tradable", "Price"],
            (table, row, line) => Items.Add(new ItemRow(
                (int)table.Integer(row, "Code", line, report), table.Text(row, "Type"), table.Text(row, "Name"),
                (int)table.Integer(row, "Hp", line, report), (int)table.Integer(row, "Mp", line, report),
                (int)table.Integer(row, "LimitLevel", line, report), (int)table.Integer(row, "Attack", line, report),
                (int)table.Integer(row, "Defence", line, report), (int)table.Integer(row, "ImageNumber", line, report),
                (int)table.Integer(row, "Rarity", line, report), (int)table.Integer(row, "MaxStack", line, report),
                (int)table.Integer(row, "Tradable", line, report), line, (int)table.Integer(row, "Price", line, report))));

    private void ReadClassStats(string path, ValidationReport report)
        => Read(path, report,
            ["ClassCode", "Level", "MaxHp", "Attack", "Defence", "MoveSpeed", "AttackRange", "AttackCooldownMs"],
            (table, row, line) => ClassStats.Add(new ClassStatRow(
                (int)table.Integer(row, "ClassCode", line, report), (int)table.Integer(row, "Level", line, report),
                (int)table.Integer(row, "MaxHp", line, report), (int)table.Integer(row, "Attack", line, report),
                (int)table.Integer(row, "Defence", line, report), table.Number(row, "MoveSpeed", line, report),
                table.Number(row, "AttackRange", line, report), (int)table.Integer(row, "AttackCooldownMs", line, report),
                line)));

    private void ReadLevelExps(string path, ValidationReport report)
        => Read(path, report, ["Level", "NeedExp"],
            (table, row, line) => LevelExps.Add(new LevelExpRow(
                (int)table.Integer(row, "Level", line, report), table.Integer(row, "NeedExp", line, report), line)));

    private void ReadNpcTypes(string path, ValidationReport report)
        => Read(path, report,
            ["NpcTypeId", "Name", "MaxHp", "Attack", "Defence", "ExpReward", "GoldReward", "RespawnMs", "AttackCooldownMs"],
            (table, row, line) => NpcTypes.Add(new NpcTypeRow(
                (int)table.Integer(row, "NpcTypeId", line, report), table.Text(row, "Name"),
                (int)table.Integer(row, "MaxHp", line, report), (int)table.Integer(row, "Attack", line, report),
                (int)table.Integer(row, "Defence", line, report), (int)table.Integer(row, "ExpReward", line, report),
                (int)table.Integer(row, "GoldReward", line, report), (int)table.Integer(row, "RespawnMs", line, report),
                (int)table.Integer(row, "AttackCooldownMs", line, report), line)));

    private void ReadNpcDrops(string path, ValidationReport report)
        => Read(path, report, ["NpcTypeId", "ItemCode", "Permille"],
            (table, row, line) => NpcDrops.Add(new NpcDropRow(
                (int)table.Integer(row, "NpcTypeId", line, report), (int)table.Integer(row, "ItemCode", line, report),
                (int)table.Integer(row, "Permille", line, report), line)));

    private void ReadSkills(string path, ValidationReport report)
        => Read(path, report,
            ["SkillId", "Name", "ClassCode", "Kind", "Target", "Power", "RangePixels", "CooldownMs", "DurationMs",
             "BuffKind", "BuffValue", "RequiredLevel", "Enabled"],
            (table, row, line) => Skills.Add(new SkillRow(
                (int)table.Integer(row, "SkillId", line, report), table.Text(row, "Name"),
                (int)table.Integer(row, "ClassCode", line, report), (int)table.Integer(row, "Kind", line, report),
                (int)table.Integer(row, "Target", line, report), (int)table.Integer(row, "Power", line, report),
                table.Number(row, "RangePixels", line, report), (int)table.Integer(row, "CooldownMs", line, report),
                (int)table.Integer(row, "DurationMs", line, report), (int)table.Integer(row, "BuffKind", line, report),
                (int)table.Integer(row, "BuffValue", line, report), (int)table.Integer(row, "RequiredLevel", line, report),
                (int)table.Integer(row, "Enabled", line, report), line)));

    private void ReadQuests(string path, ValidationReport report)
        => Read(path, report,
            ["QuestId", "Name", "Kind", "TargetId", "TargetCount", "RequiredLevel", "RewardExp", "RewardGold", "RewardItemCode", "Enabled"],
            (table, row, line) => Quests.Add(new QuestRow(
                (int)table.Integer(row, "QuestId", line, report), table.Text(row, "Name"),
                (int)table.Integer(row, "Kind", line, report), (int)table.Integer(row, "TargetId", line, report),
                (int)table.Integer(row, "TargetCount", line, report), (int)table.Integer(row, "RequiredLevel", line, report),
                (int)table.Integer(row, "RewardExp", line, report), (int)table.Integer(row, "RewardGold", line, report),
                (int)table.Integer(row, "RewardItemCode", line, report), (int)table.Integer(row, "Enabled", line, report), line)));

    private void ReadNpcSpawns(string path, ValidationReport report)
        => Read(path, report,
            ["WorldId", "NpcId", "MapId", "NpcTypeId", "SpawnX", "SpawnY", "PatrolX", "PatrolY", "MoveSpeed"],
            (table, row, line) => NpcSpawns.Add(new NpcSpawnRow(
                (int)table.Integer(row, "WorldId", line, report), table.Integer(row, "NpcId", line, report),
                (int)table.Integer(row, "MapId", line, report), (int)table.Integer(row, "NpcTypeId", line, report),
                (float)table.Number(row, "SpawnX", line, report), (float)table.Number(row, "SpawnY", line, report),
                (float)table.Number(row, "PatrolX", line, report), (float)table.Number(row, "PatrolY", line, report),
                (float)table.Number(row, "MoveSpeed", line, report), line)));

    private static void Read(string path, ValidationReport report, string[] columns, Action<CsvTable, string[], int> read)
    {
        if (!File.Exists(path))
        {
            report.Error(Path.GetFileName(path), 0, "파일이 없다.");
            return;
        }

        var table = CsvTable.Load(path, report);

        // 칸 이름이 틀렸으면 그 표의 줄마다 같은 오류가 반복될 뿐이므로 여기서 멈춘다. 헤더 오타 하나는 오류 한 건이어야 한다.
        if (!table.RequireColumns(report, columns))
        {
            return;
        }

        for (var index = 0; index < table.Rows.Count; index++)
        {
            read(table, table.Rows[index], table.LineOf(index));
        }
    }
}
