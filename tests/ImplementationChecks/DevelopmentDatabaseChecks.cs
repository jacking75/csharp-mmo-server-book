using System.Data.Common;
using System.Diagnostics;
using DatabaseMigrator;
using Microsoft.Extensions.Options;
using SharedPersistence;
using SharedWorld;

/// <summary>
/// 개발용 DB 초기화 도구(DatabaseSetup)를 실제로 돌려, 예전 DB가 최신까지 올라오고
/// 재실행해도 사용자 자료는 남고 기획 자료는 CSV 값으로 돌아오는지 본다.
/// </summary>
internal static class DevelopmentDatabaseChecks
{
    public static async Task VerifySetupAsync(string developmentDirectory)
    {
        await CreateLegacyGameDatabaseAsync(developmentDirectory);
        await RunDatabaseSetupAsync(developmentDirectory);

        var developmentOptions = new RelationalDatabaseOptions
        {
            Provider = "Sqlite",
            DataDirectory = developmentDirectory,
            Connections = new Dictionary<string, string>
            {
                ["Master"] = "Data Source=master.db;Mode=ReadWrite;Foreign Keys=True;Pooling=False",
                ["GameWorld1"] = "Data Source=game-world-1.db;Mode=ReadWrite;Foreign Keys=True;Pooling=False"
            }
        };
        var developmentFactory = new RelationalConnectionFactory(Options.Create(developmentOptions));
        await VerifyMasterFixturesAsync(developmentFactory);
        await VerifyGameDatabaseAsync(developmentFactory);

        await RunDatabaseSetupAsync(developmentDirectory);
        await VerifyRerunKeepsUserCharacterAsync(developmentFactory);
        await VerifyRerunRestoresCsvValuesAsync(developmentFactory);
    }

    private static async Task VerifyMasterFixturesAsync(RelationalConnectionFactory factory)
    {
        await using var masterConnection = await factory.OpenAsync("Master");
        await using var command = masterConnection.CreateCommand();
        if (await ScalarInt32Async(command, "SELECT COUNT(*) FROM World;") != 2)
        {
            throw new InvalidOperationException("개발 월드 fixture 검증에 실패했다.");
        }

        if (await ScalarInt32Async(command, "SELECT COUNT(*) FROM CharacterBasicLook;") != 11)
        {
            throw new InvalidOperationException("개발 기본 외형 fixture 검증에 실패했다.");
        }

        // skills.json의 스킬 10개가 Master DB에 들어가야 한다.
        if (await ScalarInt32Async(command, "SELECT COUNT(*) FROM Skill;") != 10)
        {
            throw new InvalidOperationException("개발 스킬 fixture 검증에 실패했다.");
        }

        // 스킬 값을 손으로 바꿔 두고, 아래에서 파이프라인을 다시 돌려 CSV 값으로 되돌아오는지 확인한다.
        // 예전에는 반대였다 — 이미 있는 행은 건드리지 않았고, 그래서 기획자가 CSV를 고쳐도 반영되지 않았다.
        command.CommandText = "UPDATE Skill SET Power = 999, CooldownMs = 500 WHERE SkillId = 1001;";
        await command.ExecuteNonQueryAsync();
    }

    private static async Task VerifyGameDatabaseAsync(RelationalConnectionFactory factory)
    {
        await using var gameConnection = await factory.OpenAsync("GameWorld1");
        await using var command = gameConnection.CreateCommand();
        await VerifyLegacyCharacterMigrationAsync(command);
        await VerifyNpcSpawnsAsync(command);

        command.CommandText = "INSERT INTO Character"
            + " (AccountId, Nickname, Exp, Level, Hp, Mp, LocationX, LocationY, Gold, ChannelNum, IsStatus, IsDelete)"
            + " VALUES (99, 'KeepMe', 0, 1, 100, 50, 128, 128, 0, 1, 0, 0);";
        await command.ExecuteNonQueryAsync();
    }

    private static async Task VerifyLegacyCharacterMigrationAsync(DbCommand command)
    {
        command.CommandText = "SELECT BodyType, ClassCode FROM Character WHERE Nickname = 'Legacy';";
        await using (var reader = await command.ExecuteReaderAsync())
        {
            if (!await reader.ReadAsync() || reader.GetInt32(0) != 0 || reader.GetInt32(1) != 0)
            {
                throw new InvalidOperationException("기존 캐릭터의 체형·클래스 기본값 migration에 실패했다.");
            }
        }

        var equipmentSlots = await ScalarInt32Async(command,
            "SELECT COUNT(*) FROM CharacterEquipment"
            + " WHERE CharacterId = (SELECT CharacterId FROM Character WHERE Nickname = 'Legacy')"
            + " AND CharacterItemId IS NULL AND Version = 0;");
        if (equipmentSlots != 7)
        {
            throw new InvalidOperationException("기존 캐릭터의 장비 슬롯 migration에 실패했다.");
        }

        // 0001만 올려 둔 예전 DB가 사다리 끝까지 올라와야 한다. 개수는 카탈로그에서 세므로
        // 마이그레이션을 더해도 이 검증이 깨지지 않는다.
        var expectedMigrations = MigrationCatalog.Load(RepositoryPaths.FindRoot(), DatabaseProvider.Sqlite, "game").Count;
        if (await ScalarInt32Async(command, "SELECT COUNT(*) FROM SchemaMigration;") != expectedMigrations)
        {
            throw new InvalidOperationException("SQLite Game 스키마 버전 migration에 실패했다.");
        }
    }

    private static async Task VerifyNpcSpawnsAsync(DbCommand command)
    {
        // 월드 1: 마을 7마리, 수련장 2마리, 서리늪 4마리, 동굴 3마리다.
        if (await ScalarInt32Async(command, "SELECT COUNT(*) FROM NpcSpawn;") != 16)
        {
            throw new InvalidOperationException("개발 NPC 배치 자료 검증에 실패했다.");
        }

        // 맵 자료가 바뀌어도 NPC가 막힌 칸에 갇히지 않는지 확인한다.
        command.CommandText = "SELECT MapId, SpawnX, SpawnY, PatrolX, PatrolY FROM NpcSpawn;";
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            var npcMapId = reader.GetInt32(0);
            if (!MapCatalog.IsWalkable(npcMapId, (float)reader.GetDouble(1), (float)reader.GetDouble(2))
                || !MapCatalog.IsWalkable(npcMapId, (float)reader.GetDouble(3), (float)reader.GetDouble(4)))
            {
                throw new InvalidOperationException("NPC 고정 배치가 걸을 수 없는 칸이다.");
            }
        }
    }

    private static async Task VerifyRerunKeepsUserCharacterAsync(RelationalConnectionFactory factory)
    {
        await using var gameConnection = await factory.OpenAsync("GameWorld1");
        await using var command = gameConnection.CreateCommand();
        if (await ScalarInt32Async(command, "SELECT COUNT(*) FROM Character WHERE Nickname = 'KeepMe';") != 1)
        {
            throw new InvalidOperationException("SQLite 초기화 재실행이 사용자 캐릭터를 보존하지 못했다.");
        }
    }

    private static async Task VerifyRerunRestoresCsvValuesAsync(RelationalConnectionFactory factory)
    {
        await using var masterConnection = await factory.OpenAsync("Master");
        await using var command = masterConnection.CreateCommand();
        // 기획 자료의 주인은 CSV다. 손으로 바꾼 값은 다음 반영에서 사라지는 것이 맞다.
        command.CommandText = "SELECT Power, CooldownMs FROM Skill WHERE SkillId = 1001;";
        await using var reader = await command.ExecuteReaderAsync();
        if (!await reader.ReadAsync() || reader.GetInt32(0) == 999 || reader.GetInt32(1) == 500)
        {
            throw new InvalidOperationException("파이프라인 재실행이 CSV 값을 반영하지 못했다.");
        }
    }

    private static async Task<int> ScalarInt32Async(DbCommand command, string sql)
    {
        command.CommandText = sql;
        return Convert.ToInt32(await command.ExecuteScalarAsync());
    }

    private static async Task RunDatabaseSetupAsync(string dataDirectory)
    {
        var root = Environment.CurrentDirectory;
        var toolPath = Path.Combine(root, "tools", "DatabaseSetup", "bin", "Debug", "DatabaseSetup.dll");
        var startInfo = new ProcessStartInfo("dotnet") { WorkingDirectory = root, RedirectStandardError = true };
        startInfo.ArgumentList.Add(toolPath);
        startInfo.ArgumentList.Add("--provider");
        startInfo.ArgumentList.Add("Sqlite");
        startInfo.ArgumentList.Add("--initialize-development");
        startInfo.ArgumentList.Add("--data-directory");
        startInfo.ArgumentList.Add(dataDirectory);

        using var process = Process.Start(startInfo) ?? throw new InvalidOperationException("DatabaseSetup을 시작하지 못했다.");
        var standardError = await process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException($"DatabaseSetup 실행에 실패했다: {standardError}");
        }
    }

    // migration이 나중에 더하는 것들이다. 현재 스키마에서 이것들을 빼야 "version 1 시절의 DB"가 되고,
    // 그래야 migration이 실제로 열과 표를 더하는지 확인할 수 있다. 같은 이름의 열이 다른 표에도 있으므로
    // (Character.Hp는 처음부터 있었고 CharacterRuntime.Hp는 008이 더했다) 반드시 표와 짝으로 적는다.
    // 예전 DB를 흉내 낸다: 마이그레이션 사다리의 첫 칸(0001_baseline)까지만 올린 game DB다.
    // 예전에는 현재 전체 스키마에서 "나중에 추가된 열·표"를 문자열로 골라내 되돌려 만들었는데,
    // 그 목록을 손으로 관리해야 했고 실제 마이그레이션과 어긋나도 아무도 몰랐다.
    private static async Task CreateLegacyGameDatabaseAsync(string dataDirectory)
    {
        Directory.CreateDirectory(dataDirectory);
        await File.WriteAllBytesAsync(Path.Combine(dataDirectory, "game-world-1.db"), []);

        var options = new RelationalDatabaseOptions
        {
            Provider = "Sqlite",
            DataDirectory = dataDirectory,
            Connections = new Dictionary<string, string>
            {
                ["Legacy"] = "Data Source=game-world-1.db;Mode=ReadWrite;Foreign Keys=True;Pooling=False"
            }
        };
        var factory = new RelationalConnectionFactory(Options.Create(options));
        var runner = new MigrationRunner(factory, new SqliteDatabaseDialect(), RepositoryPaths.FindRoot());
        await runner.UpAsync("Legacy", "game", targetOrder: 1);

        await using var connection = await factory.OpenAsync("Legacy");
        await using var command = connection.CreateCommand();
        command.CommandText = "INSERT INTO Character (AccountId, Nickname, Exp, Level, Hp, Mp, LocationX, LocationY, Gold)"
            + " VALUES (98, 'Legacy', 0, 1, 100, 50, 128, 128, 0);";
        await command.ExecuteNonQueryAsync();
    }
}
