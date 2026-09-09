using System.Data.Common;
using System.Text.Json;
using Microsoft.Extensions.Options;
using SharedPersistence;

if (!TryReadArguments(args, out var dataDirectory, out var error))
{
    Console.Error.WriteLine(error);
    Environment.ExitCode = 1;
    return;
}

var repositoryRoot = FindRepositoryRoot();
var fixtureDirectory = Path.Combine(repositoryRoot, "database", "fixtures");
var schemaDirectory = Path.Combine(repositoryRoot, "database", "schema", "sqlite");
var migrationDirectory = Path.Combine(repositoryRoot, "database", "migrations", "sqlite");
var options = CreateOptions(dataDirectory);
var connections = new RelationalConnectionFactory(Options.Create(options));
var defaults = await ReadFixtureAsync<CharacterDefaultsFixture>(Path.Combine(fixtureDirectory, "character-defaults.json"));
var worlds = await ReadFixtureAsync<List<WorldFixture>>(Path.Combine(fixtureDirectory, "worlds.json"));
var npcs = await ReadFixtureAsync<List<NpcFixture>>(Path.Combine(fixtureDirectory, "npcs.json"));
var skills = await ReadFixtureAsync<List<SkillFixture>>(Path.Combine(fixtureDirectory, "skills.json"));

await InitializeAsync("Account", "account.sql", connections, schemaDirectory, migrationDirectory);
await InitializeAsync("Master", "master.sql", connections, schemaDirectory, migrationDirectory);
await InitializeAsync("GameWorld1", "game.sql", connections, schemaDirectory, migrationDirectory);
await InitializeAsync("GameWorld2", "game.sql", connections, schemaDirectory, migrationDirectory);

await SeedMasterAsync(connections, worlds, defaults);
await SeedSkillsAsync(connections, skills);
await SeedGameAsync(connections, "GameWorld1", 1, npcs);
await SeedGameAsync(connections, "GameWorld2", 2, npcs);

Console.WriteLine($"SQLite development databases initialized: {Path.GetFullPath(dataDirectory)}");

static bool TryReadArguments(string[] arguments, out string dataDirectory, out string error)
{
    dataDirectory = Path.Combine(FindRepositoryRoot(), ".local-data", "sqlite");
    error = "사용법: --provider Sqlite --initialize-development [--data-directory <경로>]";
    var providerIndex = Array.IndexOf(arguments, "--provider");

    if (arguments.Length < 3 || !arguments.Contains("--initialize-development") || providerIndex < 0 ||
        providerIndex == arguments.Length - 1 ||
        !string.Equals(arguments[providerIndex + 1], "Sqlite", StringComparison.OrdinalIgnoreCase))
    {
        return false;
    }

    var directoryIndex = Array.IndexOf(arguments, "--data-directory");
    if (directoryIndex >= 0)
    {
        if (directoryIndex == arguments.Length - 1 || string.IsNullOrWhiteSpace(arguments[directoryIndex + 1]))
        {
            return false;
        }

        dataDirectory = arguments[directoryIndex + 1];
    }

    return true;
}

static RelationalDatabaseOptions CreateOptions(string dataDirectory)
{
    Directory.CreateDirectory(dataDirectory);
    var connectionNames = new Dictionary<string, string>
    {
        ["Account"] = "account.db",
        ["Master"] = "master.db",
        ["GameWorld1"] = "game-world-1.db",
        ["GameWorld2"] = "game-world-2.db"
    };

    foreach (var fileName in connectionNames.Values)
    {
        using var _ = File.Open(Path.Combine(dataDirectory, fileName), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
    }

    return new RelationalDatabaseOptions
    {
        Provider = DatabaseProvider.Sqlite.ToString(),
        DataDirectory = dataDirectory,
        Connections = connectionNames.ToDictionary(pair => pair.Key,
            pair => $"Data Source={pair.Value};Mode=ReadWrite;Foreign Keys=True;Pooling=False")
    };
}

static async Task InitializeAsync(string connectionName, string schemaName, IRelationalConnectionFactory connections,
    string schemaDirectory, string migrationDirectory)
{
    await using var connection = await connections.OpenAsync(connectionName);
    await ExecuteAsync(connection, "PRAGMA foreign_keys = ON;");
    await ExecuteAsync(connection, "PRAGMA journal_mode = WAL;");
    if (Convert.ToInt32(await ScalarAsync(connection, "PRAGMA foreign_keys;")) != 1)
    {
        throw new InvalidOperationException($"SQLite foreign_keys를 활성화하지 못했다: {connectionName}");
    }

    var requiredTables = schemaName switch
    {
        "account.sql" => new[] { "SchemaVersion", "Account" },
        "master.sql" => new[] { "SchemaVersion", "World", "CharacterInfo", "CharacterBasicLook", "Level", "Item", "ItemType" },
        "game.sql" => new[] { "SchemaVersion", "Character", "CharacterItem", "CharacterLook", "CharacterRuntime", "OperationReceipt", "NpcSpawn", "NpcState", "NpcWorldLease" },
        _ => throw new InvalidOperationException($"알 수 없는 SQLite 스키마다: {schemaName}")
    };
    var applicationTableCount = Convert.ToInt32(await ScalarAsync(connection,
        "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name NOT LIKE 'sqlite_%';"));

    if (applicationTableCount == 0)
    {
        await ExecuteAsync(connection, await File.ReadAllTextAsync(Path.Combine(schemaDirectory, schemaName)));
        await ExecuteAsync(connection, await File.ReadAllTextAsync(Path.Combine(migrationDirectory, "001-initial.sql")),
            ("$version", 1L), ("$appliedAt", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()));
        if (schemaName == "game.sql")
        {
            await ExecuteAsync(connection, "INSERT INTO SchemaVersion (Version, AppliedAtUnixMs) VALUES (2, $appliedAt), (3, $appliedAt);",
                ("$appliedAt", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()));
        }
        else if (schemaName == "master.sql")
        {
            await ExecuteAsync(connection, "INSERT INTO SchemaVersion (Version, AppliedAtUnixMs) VALUES (2, $appliedAt), (3, $appliedAt), (4, $appliedAt);",
                ("$appliedAt", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()));
        }
        return;
    }

    var availableTables = Convert.ToInt32(await ScalarAsync(connection,
        $"SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name IN ({string.Join(", ", requiredTables.Select(name => $"'{name}'"))});"));
    if (availableTables != requiredTables.Length)
    {
        throw new InvalidOperationException($"SQLite 스키마가 현재 버전과 다르다. migration이 필요하다: {connectionName}");
    }

    var version = await ScalarAsync(connection, "SELECT Version FROM SchemaVersion ORDER BY Version DESC LIMIT 1;");
    var currentVersion = version is null ? 0 : Convert.ToInt64(version);
    if (schemaName == "game.sql" && currentVersion == 1)
    {
        await ExecuteAsync(connection, await File.ReadAllTextAsync(Path.Combine(migrationDirectory, "002-online-character-equipment.sql")),
            ("$appliedAt", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()));
        currentVersion = 2;
    }
    if (schemaName == "game.sql" && currentVersion == 2)
    {
        await ExecuteAsync(connection, await File.ReadAllTextAsync(Path.Combine(migrationDirectory, "004-item-enhance-and-new-slots.sql")),
            ("$appliedAt", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()));
        currentVersion = 3;
    }
    if (schemaName == "master.sql" && currentVersion == 1)
    {
        await ExecuteAsync(connection, await File.ReadAllTextAsync(Path.Combine(migrationDirectory, "003-item-rarity.sql")),
            ("$appliedAt", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()));
        currentVersion = 2;
    }
    if (schemaName == "master.sql" && currentVersion == 2)
    {
        await ExecuteAsync(connection, await File.ReadAllTextAsync(Path.Combine(migrationDirectory, "005-skill.sql")),
            ("$appliedAt", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()));
        currentVersion = 3;
    }
    if (schemaName == "master.sql" && currentVersion == 3)
    {
        await ExecuteAsync(connection, await File.ReadAllTextAsync(Path.Combine(migrationDirectory, "006-world-gateway-port.sql")),
            ("$appliedAt", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()));
        currentVersion = 4;
    }

    var expectedVersion = schemaName switch { "game.sql" => 3, "master.sql" => 4, _ => 1 };
    if (currentVersion != expectedVersion)
    {
        throw new InvalidOperationException($"지원하지 않는 스키마 버전이다: {connectionName}");
    }

    if (schemaName == "game.sql" && Convert.ToInt32(await ScalarAsync(connection,
            "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = 'CharacterEquipment';")) != 1)
    {
        throw new InvalidOperationException($"SQLite 장비 스키마가 없다: {connectionName}");
    }

    if (schemaName == "master.sql" && Convert.ToInt32(await ScalarAsync(connection,
            "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = 'Skill';")) != 1)
    {
        throw new InvalidOperationException($"SQLite 스킬 스키마가 없다: {connectionName}");
    }
}

static async Task SeedMasterAsync(IRelationalConnectionFactory connections, IReadOnlyList<WorldFixture> worlds,
    CharacterDefaultsFixture defaults)
{
    await using var connection = await connections.OpenAsync("Master");
    foreach (var world in worlds)
    {
        await EnsureAsync(connection, "SELECT WorldName FROM World WHERE WorldId = $id;", world.WorldName,
            "INSERT INTO World (WorldId, WorldName, GateWayIp, GateWayPort) VALUES ($id, $name, $ip, $port);",
            ("$id", world.WorldId), ("$name", world.WorldName), ("$ip", world.GatewayIp), ("$port", world.GatewayPort));
    }

    var info = defaults.CharacterInfo;
    await EnsureAsync(connection, "SELECT Code FROM CharacterInfo WHERE Code = $code;", info.Code,
        "INSERT INTO CharacterInfo (Code, Exp, Level, Hp, Mp, LocationX, LocationY, Gold) VALUES ($code, $exp, $level, $hp, $mp, $x, $y, $gold);",
        ("$code", info.Code), ("$exp", info.Exp), ("$level", info.Level), ("$hp", info.Hp), ("$mp", info.Mp),
        ("$x", info.LocationX), ("$y", info.LocationY), ("$gold", info.Gold));

    foreach (var look in defaults.BasicLooks)
    {
        await EnsureAsync(connection, "SELECT Type FROM CharacterBasicLook WHERE Code = $code;", look.Type,
            "INSERT INTO CharacterBasicLook (Code, Type, Name) VALUES ($code, $type, $name);",
            ("$code", look.Code), ("$type", look.Type), ("$name", look.Name));
        await EnsureAsync(connection, "SELECT Code FROM Item WHERE Code = $code;", look.Code,
            "INSERT INTO Item (Code, Type, Name, Hp, Mp, Tradable, Price, LimitLevel, Attack, Defence, ImageNumber) VALUES ($code, $type, $name, 0, 0, 0, 0, 1, 0, 0, 0);",
            ("$code", look.Code), ("$type", "BasicLook"), ("$name", look.Name));
    }

    var level = defaults.Level;
    await EnsureAsync(connection, "SELECT Code FROM Level WHERE Code = $code;", level.Code,
        "INSERT INTO Level (Code, Level, Attack, Defence, Hp, Mp, NeedExp) VALUES ($code, $level, $attack, $defence, $hp, $mp, $needExp);",
        ("$code", level.Code), ("$level", level.Level), ("$attack", level.Attack), ("$defence", level.Defence),
        ("$hp", level.Hp), ("$mp", level.Mp), ("$needExp", level.NeedExp));

    foreach (var itemType in defaults.ItemTypes)
    {
        await EnsureAsync(connection, "SELECT Type FROM ItemType WHERE Code = $code;", itemType.Type,
            "INSERT INTO ItemType (Code, Type, Name) VALUES ($code, $type, $name);",
            ("$code", itemType.Code), ("$type", itemType.Type), ("$name", itemType.Name));
    }

    foreach (var item in defaults.EquipmentItems)
    {
        await EnsureAsync(connection, "SELECT Type FROM Item WHERE Code = $code;", item.Type,
            "INSERT INTO Item (Code, Type, Name, Hp, Mp, Tradable, Price, LimitLevel, Attack, Defence, ImageNumber, Rarity) VALUES ($code, $type, $name, 0, 0, 0, 0, $level, $attack, $defence, $image, $rarity);",
            ("$code", item.Code), ("$type", item.Type), ("$name", item.Name), ("$level", item.LimitLevel),
            ("$attack", item.Attack), ("$defence", item.Defence), ("$image", item.ImageNumber), ("$rarity", item.Rarity));
    }
}

// 스킬은 값이 게임 규칙 그 자체다. 이미 있는 행은 운영자가 바꾼 값으로 보고 건드리지 않고 없는 스킬만 넣는다.
static async Task SeedSkillsAsync(IRelationalConnectionFactory connections, IReadOnlyList<SkillFixture> skills)
{
    await using var connection = await connections.OpenAsync("Master");
    foreach (var skill in skills)
    {
        if (await ScalarAsync(connection, "SELECT SkillId FROM Skill WHERE SkillId = $id;", ("$id", skill.SkillId)) is not null) continue;
        await ExecuteAsync(connection,
            "INSERT INTO Skill (SkillId, Name, ClassCode, Kind, Target, Power, RangePixels, CooldownMs, DurationMs, BuffKind, BuffValue, RequiredLevel, Enabled) "
            + "VALUES ($id, $name, $class, $kind, $target, $power, $range, $cooldown, $duration, $buffKind, $buffValue, $level, 1);",
            ("$id", skill.SkillId), ("$name", skill.Name), ("$class", skill.ClassCode), ("$kind", skill.Kind),
            ("$target", skill.Target), ("$power", skill.Power), ("$range", skill.RangePixels),
            ("$cooldown", skill.CooldownMs), ("$duration", skill.DurationMs), ("$buffKind", skill.BuffKind),
            ("$buffValue", skill.BuffValue), ("$level", skill.RequiredLevel));
    }
}

static async Task SeedGameAsync(IRelationalConnectionFactory connections, string connectionName, int worldId,
    IReadOnlyList<NpcFixture> npcs)
{
    await using var connection = await connections.OpenAsync(connectionName);
    foreach (var npc in npcs.Where(npc => npc.WorldId == worldId))
    {
        await EnsureAsync(connection, "SELECT MapId FROM NpcSpawn WHERE NpcId = $id;", npc.MapId,
            "INSERT INTO NpcSpawn (NpcId, MapId, SpawnX, SpawnY, PatrolX, PatrolY, MoveSpeed, Enabled) VALUES ($id, $mapId, $spawnX, $spawnY, $patrolX, $patrolY, $moveSpeed, 1);",
            ("$id", npc.NpcId), ("$mapId", npc.MapId), ("$spawnX", npc.SpawnX), ("$spawnY", npc.SpawnY),
            ("$patrolX", npc.PatrolX), ("$patrolY", npc.PatrolY), ("$moveSpeed", npc.MoveSpeed));
        await EnsureAsync(connection, "SELECT NpcId FROM NpcState WHERE NpcId = $id;", npc.NpcId,
            "INSERT INTO NpcState (NpcId, PositionX, PositionY, PatrolTarget, StateVersion) VALUES ($id, $x, $y, 0, 0);",
            ("$id", npc.NpcId), ("$x", npc.SpawnX), ("$y", npc.SpawnY));
    }

    await EnsureAsync(connection, "SELECT Id FROM NpcWorldLease WHERE Id = 1;", 1,
        "INSERT INTO NpcWorldLease (Id, OwnerId, OwnerEpoch, LeaseExpiresAtUnixMs) VALUES (1, NULL, 0, NULL);");
}

static async Task EnsureAsync(DbConnection connection, string existingSql, object expectedValue, string insertSql,
    params (string Name, object? Value)[] parameters)
{
    var existing = await ScalarAsync(connection, existingSql, parameters.Where(parameter => existingSql.Contains(parameter.Name, StringComparison.Ordinal)).ToArray());
    if (existing is not null)
    {
        if (!Equals(Convert.ToString(existing), Convert.ToString(expectedValue)))
        {
            throw new InvalidOperationException("기존 fixture 값이 현재 개발 fixture와 다르다. migration을 준비해야 한다.");
        }

        return;
    }

    await ExecuteAsync(connection, insertSql, parameters);
}

static async Task<object?> ScalarAsync(DbConnection connection, string sql, params (string Name, object? Value)[] parameters)
{
    await using var command = connection.CreateCommand();
    command.CommandText = sql;
    AddParameters(command, parameters);
    return await command.ExecuteScalarAsync();
}

static async Task ExecuteAsync(DbConnection connection, string sql, params (string Name, object? Value)[] parameters)
{
    await using var command = connection.CreateCommand();
    command.CommandText = sql;
    AddParameters(command, parameters);
    await command.ExecuteNonQueryAsync();
}

static void AddParameters(DbCommand command, IEnumerable<(string Name, object? Value)> parameters)
{
    foreach (var (name, value) in parameters)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.Value = value ?? DBNull.Value;
        command.Parameters.Add(parameter);
    }
}

static async Task<T> ReadFixtureAsync<T>(string path)
{
    await using var stream = File.OpenRead(path);
    return await JsonSerializer.DeserializeAsync<T>(stream, new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
           ?? throw new InvalidOperationException($"fixture를 읽을 수 없다: {path}");
}

static string FindRepositoryRoot()
{
    var directory = new DirectoryInfo(Environment.CurrentDirectory);
    while (directory is not null)
    {
        if (Directory.Exists(Path.Combine(directory.FullName, "database")))
        {
            return directory.FullName;
        }

        directory = directory.Parent;
    }

    throw new InvalidOperationException("database 디렉터리가 있는 저장소 루트를 찾을 수 없다.");
}

sealed record SkillFixture(int SkillId, string Name, int ClassCode, int Kind, int Target, int Power, double RangePixels,
    int CooldownMs, int DurationMs, int BuffKind, int BuffValue, int RequiredLevel);
sealed record WorldFixture(int WorldId, string WorldName, string GatewayIp, string GatewayPort);
sealed record CharacterInfoFixture(int Code, int Exp, int Level, int Hp, int Mp, int LocationX, int LocationY, long Gold);
sealed record BasicLookFixture(int Code, int Type, string Name);
sealed record LevelFixture(int Code, int Level, int Attack, int Defence, int Hp, int Mp, long NeedExp);
sealed record ItemTypeFixture(int Code, int Type, string Name);
sealed record EquipmentItemFixture(int Code, string Type, string Name, int ImageNumber, int LimitLevel, int Attack, int Defence, int Rarity);
sealed record CharacterDefaultsFixture(CharacterInfoFixture CharacterInfo, List<BasicLookFixture> BasicLooks,
    LevelFixture Level, List<ItemTypeFixture> ItemTypes, List<EquipmentItemFixture> EquipmentItems);
sealed record NpcFixture(int WorldId, long NpcId, int MapId, float SpawnX, float SpawnY, float PatrolX, float PatrolY, float MoveSpeed);
