using System.Data.Common;
using DatabaseMigrator;
using Microsoft.Extensions.Options;
using SharedPersistence;

// 스키마: 마이그레이션 사다리 올리기·되돌리기, 축소 차단, 재실행, 계약 검사용 기초 자료.
internal static partial class DatabaseContractVerification
{
    /// <summary>
    /// 스키마를 마이그레이션으로 만든다. 예전에는 <c>database/schema/{provider}</c> 의 전체 스키마를 통째로 실행해서
    /// MySQL·PostgreSQL 마이그레이션이 한 번도 실행되지 않았고, 그래서 깨져 있어도 아무도 몰랐다.
    /// 지금은 이 검증이 곧 세 Provider 마이그레이션 사다리의 실행 증거다.
    /// </summary>
    private static async Task InitializeSchemasAsync(RelationalDatabaseOptions options)
    {
        var runner = new MigrationRunner(new RelationalConnectionFactory(Options.Create(options)),
            CreateDialect(options.GetProvider()), RepositoryPaths.FindRoot());

        foreach (var logicalName in LogicalDatabases)
        {
            var applied = await runner.UpAsync(logicalName, MigrationDatabases[logicalName]);
            Require(applied.Count > 0, $"migration: {logicalName} migrations did not run.");
        }

        // 되돌리기 짝이 실제로 도는지도 여기서 본다. up만 검증하면 down 스크립트는 영원히 실행되지 않는다.
        // 마이그레이션이 늘어도 이 검증이 깨지지 않도록 개수는 카탈로그에서 센다.
        var expected = MigrationCatalog.Load(RepositoryPaths.FindRoot(), options.GetProvider(), "game").Count - 1;
        var reverted = await runner.DownAsync("Game2", "game", targetOrder: 1);
        Require(reverted.Count == expected, $"migration: game rollback reverted {reverted.Count} of {expected} migrations.");
        Require((await runner.StatusAsync("Game2", "game")).Count(status => status.Applied) == 1,
            "migration: rollback left extra migrations applied.");

        // 되돌린 뒤 다시 올리는 것은 "빈 DB"가 아니다(저널에 0001 이 남아 있다). 그래서 축소를 명시적으로 허락한다 —
        // 상용에서도 그 판단은 사람이 한다.
        var reapplied = await runner.UpAsync("Game2", "game", allowContract: true);
        Require(reapplied.Count == expected, $"migration: game re-apply after rollback ran {reapplied.Count} of {expected} migrations.");

        // 허락 없이 축소를 얹으려 하면 막혀야 한다. 이 한 줄이 무중단 배포를 지키는 실제 장치다.
        await VerifyContractGuardAsync(runner, options);
    }

    /// <summary>
    /// 축소 마이그레이션이 <b>돌고 있는 DB</b> 에 그냥 적용되지 않는가.
    ///
    /// 사다리를 축소 직전까지만 올려 둔 뒤 그 다음 칸을 허락 없이 올려 본다. 막히면 통과다.
    /// 막지 못하면 그것은 곧 "새 앱이 뜨기 전에 옛 열이 사라지는" 배포이고, 그 순간이 장애다.
    /// </summary>
    private static async Task VerifyContractGuardAsync(MigrationRunner runner, RelationalDatabaseOptions options)
    {
        var contract = MigrationCatalog.Load(RepositoryPaths.FindRoot(), options.GetProvider(), "game")
            .FirstOrDefault(migration => migration.Phase == MigrationPhase.Contract);
        if (contract is null)
        {
            return;
        }

        await runner.DownAsync("Game2", "game", targetOrder: contract.Order - 1);
        var blocked = false;
        try
        {
            await runner.UpAsync("Game2", "game");
        }
        catch (InvalidOperationException)
        {
            blocked = true;
        }

        Require(blocked, $"migration: contract migration {contract.Id} was applied without --allow-contract.");

        var allowed = await runner.UpAsync("Game2", "game", allowContract: true);
        Require(allowed.Contains(contract.Id), $"migration: contract migration {contract.Id} did not apply even with --allow-contract.");
    }

    /// <summary>스키마 재실행 전에 넣어 둔 계정 한 줄이 재실행 뒤에도 그대로 남는지 본다.</summary>
    private static async Task VerifyReapplyPreservesDataAsync(RelationalDatabaseOptions options, IRelationalConnectionFactory factory,
        IDatabaseDialect dialect)
    {
        await using var accountConnection = await factory.OpenAsync("Account");
        var marker = $"p{Guid.NewGuid():N}"[..13] + "@example.com";
        await ExecuteAsync(accountConnection,
            $"INSERT INTO {dialect.QuoteIdentifier("Account")} ({dialect.QuoteIdentifier("Email")},"
            + $"{dialect.QuoteIdentifier("SaltValue")},{dialect.QuoteIdentifier("HashedPassword")})"
            + $" VALUES (@email,@salt,@hash)",
            ("@email", marker), ("@salt", new string('a', 64)), ("@hash", new string('b', 64)));

        await ReapplyMigrationsAsync(options);

        var preserved = await ScalarAsync(accountConnection,
            $"SELECT COUNT(*) FROM {dialect.QuoteIdentifier("Account")} WHERE {dialect.QuoteIdentifier("Email")}=@email",
            ("@email", marker));
        Require(Convert.ToInt32(preserved) == 1, "migration reapply: schema reapply did not preserve data.");
    }

    /// <summary>이미 최신인 DB에 다시 돌려도 아무 일이 없어야 한다. 저널이 없던 시절에는 여기서 자료가 날아갔다.</summary>
    private static async Task ReapplyMigrationsAsync(RelationalDatabaseOptions options)
    {
        var runner = new MigrationRunner(new RelationalConnectionFactory(Options.Create(options)),
            CreateDialect(options.GetProvider()), RepositoryPaths.FindRoot());
        foreach (var logicalName in LogicalDatabases)
        {
            var applied = await runner.UpAsync(logicalName, MigrationDatabases[logicalName]);
            Require(applied.Count == 0, $"migration reapply: {logicalName} re-applied {applied.Count} migrations.");
        }
    }

    private static async Task SeedAsync(RelationalDatabaseOptions options)
    {
        var factory = new RelationalConnectionFactory(Options.Create(options));
        var dialect = CreateDialect(options.GetProvider());

        await using (var connection = await factory.OpenAsync("Master"))
        {
            await SeedMasterAsync(connection, dialect.QuoteIdentifier);
        }

        foreach (var logicalName in new[] { "Game1", "Game2" })
        {
            await using var connection = await factory.OpenAsync(logicalName);
            await SeedNpcSpawnsAsync(connection, dialect.QuoteIdentifier);
        }
    }

    private static async Task SeedMasterAsync(DbConnection connection, Func<string, string> q)
    {
        await ExecuteAsync(connection,
            $"INSERT INTO {q("CharacterInfo")} ({q("Code")},{q("Exp")},{q("Level")},{q("Hp")},{q("Mp")},{q("LocationX")},"
            + $"{q("LocationY")},{q("Gold")}) SELECT 0,0,1,100,50,1312,896,0"
            + $" WHERE NOT EXISTS (SELECT 1 FROM {q("CharacterInfo")} WHERE {q("Code")}=0)");

        for (var type = 1; type <= 7; type++)
        {
            await ExecuteAsync(connection,
                $"INSERT INTO {q("CharacterBasicLook")} ({q("Code")},{q("Type")},{q("Name")}) SELECT @code,@type,@name"
                + $" WHERE NOT EXISTS (SELECT 1 FROM {q("CharacterBasicLook")} WHERE {q("Code")}=@code)",
                ("@code", 1000 + type), ("@type", type), ("@name", $"Look{type}"));
        }

        for (int variant = 0; variant <= 4; variant++)
        {
            int code = variant == 0 ? 1003 : 1007 + variant;
            await ExecuteAsync(connection,
                $"INSERT INTO {q("CharacterBasicLook")} ({q("Code")},{q("Type")},{q("Name")}) SELECT @code,3,@name"
                + $" WHERE NOT EXISTS (SELECT 1 FROM {q("CharacterBasicLook")} WHERE {q("Code")}=@code)",
                ("@code", code), ("@name", $"Hair{variant}"));
            await ExecuteAsync(connection,
                $"INSERT INTO {q("Item")} ({q("Code")},{q("Type")},{q("Name")},{q("Hp")},{q("Mp")},{q("Tradable")},{q("Price")},"
                + $"{q("LimitLevel")},{q("Attack")},{q("Defence")},{q("ImageNumber")})"
                + $" SELECT @code,'BasicLook',@name,0,0,0,0,1,0,0,@image"
                + $" WHERE NOT EXISTS (SELECT 1 FROM {q("Item")} WHERE {q("Code")}=@code)",
                ("@code", code), ("@name", $"Hair{variant}"), ("@image", variant));
        }

        var equipmentSlots = new[] { ("Hat", 0), ("Top", 1), ("Bottom", 2), ("Shield", 3), ("Weapon", 4), ("Accessory", 5), ("Gem", 6) };
        foreach (var (type, slot) in equipmentSlots)
        {
            for (var variant = 1; variant <= 3; variant++)
            {
                var code = 2100 + slot * 100 + variant;
                await ExecuteAsync(connection,
                    $"INSERT INTO {q("Item")} ({q("Code")},{q("Type")},{q("Name")},{q("Hp")},{q("Mp")},{q("Tradable")},{q("Price")},"
                    + $"{q("LimitLevel")},{q("Attack")},{q("Defence")},{q("ImageNumber")})"
                    + $" SELECT @code,@type,@name,0,0,0,0,1,0,0,@image"
                    + $" WHERE NOT EXISTS (SELECT 1 FROM {q("Item")} WHERE {q("Code")}=@code)",
                    ("@code", code), ("@type", type), ("@name", $"{type}{variant}"), ("@image", variant));
            }
        }
    }

    private static async Task SeedNpcSpawnsAsync(DbConnection connection, Func<string, string> q)
    {
        foreach (var npcId in new long[] { 101, 102 })
        {
            await ExecuteAsync(connection,
                $"INSERT INTO {q("NpcSpawn")} ({q("NpcId")},{q("MapId")},{q("SpawnX")},{q("SpawnY")},{q("PatrolX")},{q("PatrolY")},"
                + $"{q("MoveSpeed")},{q("Enabled")}) SELECT @id,1,336,640,592,640,64,1"
                + $" WHERE NOT EXISTS (SELECT 1 FROM {q("NpcSpawn")} WHERE {q("NpcId")}=@id)",
                ("@id", npcId));
        }
    }
}
