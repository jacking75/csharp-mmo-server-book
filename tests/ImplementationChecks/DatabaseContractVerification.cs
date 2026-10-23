using System.Data.Common;
using DatabaseMigrator;
using DBWorkerServer;
using LoginServer.Domain;
using LoginServer.Infrastructure.Database;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using SharedPersistence;
using SharedProtocol;
using SqlKata.Compilers;
using SqlKata.Execution;
using StackExchange.Redis;

internal static partial class DatabaseContractVerification
{
    private static readonly string[] LogicalDatabases = ["Account", "Master", "Game1", "Game2", "Log"];

    // 논리 연결 이름 -> 마이그레이션 폴더. 월드 DB 두 벌은 같은 game 사다리를 쓴다.
    private static readonly Dictionary<string, string> MigrationDatabases = new()
    {
        ["Account"] = "account",
        ["Master"] = "master",
        ["Game1"] = "game",
        ["Game2"] = "game",
        ["Log"] = "log",
    };

    public static async Task RunAsync(string providerName, bool includeRedis = true)
    {
        var provider = ParseProvider(providerName);
        var temporaryDirectory = Path.Combine(Path.GetTempPath(), $"db03-{provider}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(temporaryDirectory);

        try
        {
            var options = CreateOptions(provider, temporaryDirectory);
            await VerifyInvalidConfigurationAsync(provider, temporaryDirectory);
            await InitializeSchemasAsync(options);
            await SeedAsync(options);
            await VerifyContractsAsync(options, includeRedis);
            if (_passedAssertions == 0) throw new InvalidOperationException("DB03 contract checks ran no assertions.");
            Console.WriteLine($"DB03 {(includeRedis ? "all" : "all except Redis")} contract checks passed for {provider}. Assertions={_passedAssertions}");
        }
        finally
        {
            if (Directory.Exists(temporaryDirectory))
            {
                Directory.Delete(temporaryDirectory, true);
            }
        }
    }

    private static DatabaseProvider ParseProvider(string providerName) => providerName.ToLowerInvariant() switch
    {
        "sqlite" => DatabaseProvider.Sqlite,
        "mysql" => DatabaseProvider.MySql,
        "postgresql" => DatabaseProvider.PostgreSql,
        _ => throw new InvalidOperationException($"Unsupported --provider value: {providerName}")
    };

    private static RelationalDatabaseOptions CreateOptions(DatabaseProvider provider, string dataDirectory)
    {
        if (provider == DatabaseProvider.Sqlite)
        {
            var connections = LogicalDatabases.ToDictionary(
                name => name,
                name => $"Data Source={name.ToLowerInvariant()}.db;Mode=ReadWrite;Foreign Keys=True;Pooling=False",
                StringComparer.OrdinalIgnoreCase);
            foreach (var name in LogicalDatabases)
            {
                File.WriteAllBytes(Path.Combine(dataDirectory, $"{name.ToLowerInvariant()}.db"), []);
            }

            return new RelationalDatabaseOptions
            {
                Provider = "Sqlite",
                DataDirectory = dataDirectory,
                Connections = connections
            };
        }

        var prefix = provider == DatabaseProvider.MySql ? "MYSQL" : "POSTGRESQL";
        var externalConnections = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var logicalName in LogicalDatabases)
        {
            var environmentName = $"MMORPG_DB03_{prefix}_{logicalName.ToUpperInvariant()}";
            externalConnections[logicalName] = Environment.GetEnvironmentVariable(environmentName)
                ?? throw new InvalidOperationException($"DB03 connection environment variable is missing: {environmentName}");
        }

        return new RelationalDatabaseOptions
        {
            Provider = provider == DatabaseProvider.MySql ? "MySql" : "PostgreSql",
            Connections = externalConnections
        };
    }

    private static async Task VerifyInvalidConfigurationAsync(DatabaseProvider provider, string dataDirectory)
    {
        var unknownRejected = false;
        try
        {
            _ = new RelationalConnectionFactory(Options.Create(new RelationalDatabaseOptions { Provider = "Unknown" }));
        }
        catch (InvalidOperationException)
        {
            unknownRejected = true;
        }

        Require(unknownRejected, "provider config: unknown provider was accepted.");

        var missing = new RelationalDatabaseOptions { Provider = provider.ToString() };
        var missingRejected = false;
        try
        {
            _ = missing.GetConnectionString("Account");
        }
        catch (InvalidOperationException)
        {
            missingRejected = true;
        }

        Require(missingRejected, "provider config: missing connection was accepted.");

        var sqliteOutside = new RelationalDatabaseOptions
        {
            Provider = "Sqlite",
            DataDirectory = dataDirectory,
            Connections = new Dictionary<string, string> { ["Probe"] = "Data Source=../outside.db" }
        };
        var outsideRejected = false;
        try
        {
            _ = sqliteOutside.GetConnectionString("Probe");
        }
        catch (InvalidOperationException)
        {
            outsideRejected = true;
        }

        Require(outsideRejected, "provider config: SQLite path escape was accepted.");
        await Task.CompletedTask;
    }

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
        Require((await runner.StatusAsync("Game2", "game")).Count(status => status.Applied) == 1, "migration: rollback left extra migrations applied.");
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
        if (contract is null) return;

        await runner.DownAsync("Game2", "game", targetOrder: contract.Order - 1);
        var blocked = false;
        try { await runner.UpAsync("Game2", "game"); }
        catch (InvalidOperationException) { blocked = true; }
        Require(blocked, $"migration: contract migration {contract.Id} was applied without --allow-contract.");

        var allowed = await runner.UpAsync("Game2", "game", allowContract: true);
        Require(allowed.Contains(contract.Id), $"migration: contract migration {contract.Id} did not apply even with --allow-contract.");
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
        var q = dialect.QuoteIdentifier;

        await using (var connection = await factory.OpenAsync("Master"))
        {
            await ExecuteAsync(connection,
                $"INSERT INTO {q("CharacterInfo")} ({q("Code")},{q("Exp")},{q("Level")},{q("Hp")},{q("Mp")},{q("LocationX")},{q("LocationY")},{q("Gold")}) SELECT 0,0,1,100,50,1312,896,0 WHERE NOT EXISTS (SELECT 1 FROM {q("CharacterInfo")} WHERE {q("Code")}=0)");
            for (var type = 1; type <= 7; type++)
            {
                await ExecuteAsync(connection,
                    $"INSERT INTO {q("CharacterBasicLook")} ({q("Code")},{q("Type")},{q("Name")}) SELECT @code,@type,@name WHERE NOT EXISTS (SELECT 1 FROM {q("CharacterBasicLook")} WHERE {q("Code")}=@code)",
                    ("@code", 1000 + type), ("@type", type), ("@name", $"Look{type}"));
            }
            for (int variant = 0; variant <= 4; variant++)
            {
                int code = variant == 0 ? 1003 : 1007 + variant;
                await ExecuteAsync(connection,
                    $"INSERT INTO {q("CharacterBasicLook")} ({q("Code")},{q("Type")},{q("Name")}) SELECT @code,3,@name WHERE NOT EXISTS (SELECT 1 FROM {q("CharacterBasicLook")} WHERE {q("Code")}=@code)",
                    ("@code", code), ("@name", $"Hair{variant}"));
                await ExecuteAsync(connection,
                    $"INSERT INTO {q("Item")} ({q("Code")},{q("Type")},{q("Name")},{q("Hp")},{q("Mp")},{q("Tradable")},{q("Price")},{q("LimitLevel")},{q("Attack")},{q("Defence")},{q("ImageNumber")}) SELECT @code,'BasicLook',@name,0,0,0,0,1,0,0,@image WHERE NOT EXISTS (SELECT 1 FROM {q("Item")} WHERE {q("Code")}=@code)",
                    ("@code", code), ("@name", $"Hair{variant}"), ("@image", variant));
            }
            foreach (var (type, slot) in new[] { ("Hat", 0), ("Top", 1), ("Bottom", 2), ("Shield", 3), ("Weapon", 4), ("Accessory", 5), ("Gem", 6) })
            {
                for (var variant = 1; variant <= 3; variant++)
                {
                    var code = 2100 + slot * 100 + variant;
                    await ExecuteAsync(connection,
                        $"INSERT INTO {q("Item")} ({q("Code")},{q("Type")},{q("Name")},{q("Hp")},{q("Mp")},{q("Tradable")},{q("Price")},{q("LimitLevel")},{q("Attack")},{q("Defence")},{q("ImageNumber")}) SELECT @code,@type,@name,0,0,0,0,1,0,0,@image WHERE NOT EXISTS (SELECT 1 FROM {q("Item")} WHERE {q("Code")}=@code)",
                        ("@code", code), ("@type", type), ("@name", $"{type}{variant}"), ("@image", variant));
                }
            }
        }

        foreach (var logicalName in new[] { "Game1", "Game2" })
        {
            await using var connection = await factory.OpenAsync(logicalName);
            foreach (var npcId in new long[] { 101, 102 })
            {
                await ExecuteAsync(connection,
                    $"INSERT INTO {q("NpcSpawn")} ({q("NpcId")},{q("MapId")},{q("SpawnX")},{q("SpawnY")},{q("PatrolX")},{q("PatrolY")},{q("MoveSpeed")},{q("Enabled")}) SELECT @id,1,336,640,592,640,64,1 WHERE NOT EXISTS (SELECT 1 FROM {q("NpcSpawn")} WHERE {q("NpcId")}=@id)",
                    ("@id", npcId));
            }
        }
    }

    private static async Task VerifyContractsAsync(RelationalDatabaseOptions options, bool includeRedis)
    {
        var provider = options.GetProvider();
        var dialect = CreateDialect(provider);
        var factory = new RelationalConnectionFactory(Options.Create(options));
        var accountRepository = new AccountRepository(factory, dialect, NullLogger<AccountRepository>.Instance);

        var accountCreates = Enumerable.Range(0, 8)
            .Select(index => accountRepository.CreateAccountAsync($"d{Guid.NewGuid():N}"[..13] + $"-{index}@example.com", "Pass1234!"));
        var accounts = await Task.WhenAll(accountCreates);
        Require(accounts.All(result => result.ErrorCode == ErrorCode.None && result.AccountId > 0),
            $"concurrency: parallel account insert failed: {string.Join(',', accounts.Select(result => $"{result.ErrorCode}:{result.AccountId}"))}");
        Require(accounts.Select(result => result.AccountId).Distinct().Count() == accounts.Length, "concurrency: account IDs collided.");

        var repositories = new Dictionary<int, CharacterRepository>
        {
            [1] = CreateCharacterRepository(options, dialect, "Game1", 1),
            [2] = CreateCharacterRepository(options, dialect, "Game2", 2)
        };

        var accountId = accounts[0].AccountId;
        var firstWorld = repositories[1];
        var secondWorld = repositories[2];
        var first = await CreateCharacterAsync(firstWorld, 1, accountId, "한글A");
        var second = await CreateCharacterAsync(secondWorld, 2, accountId, "한글A");
        Require(first > 0 && second > 0, "unicode nickname: character create failed.");
        Require((await firstWorld.ListAsync(accountId, CancellationToken.None)).Data?.Characters.Single().CharacterId == first,
            "seed data: world 1 list contract failed.");
        Require((await secondWorld.ListAsync(accountId, CancellationToken.None)).Data?.Characters.Single().CharacterId == second,
            "world isolation: world 2 isolation failed.");
        var typed = await CreateCharacterAsync(firstWorld, 1, accountId + 100, "Typed", (byte)CharacterBodyType.Female, (byte)CharacterClassCode.Archer);
        var typedList = await firstWorld.ListAsync(accountId + 100, CancellationToken.None);
        Require(typed > 0 && typedList.Data?.Characters.Single() is { BodyType: (byte)CharacterBodyType.Female, ClassCode: (byte)CharacterClassCode.Archer },
            "seed data: character body/class contract failed.");
        var typedEquipment = await firstWorld.LoadEquipmentAsync(new EquipmentLoadRequest { WorldId = 1, CharacterId = typed }, CancellationToken.None);
        Require(typedEquipment.Result == 0 && typedEquipment.Data?.Appearance is
            {
                BodyType: (byte)CharacterBodyType.Female,
                ClassCode: (byte)CharacterClassCode.Archer,
                Hat: 3,
                Top: 3,
                Bottom: 3,
                Shield: 0,
                Weapon: 3,
            }, "seed data: class default equipment contract failed.");
        var typedDefaults = (await firstWorld.DefaultsAsync(CancellationToken.None)).Data!;
        var invalidIdentity = await firstWorld.CreateAsync(new CharacterCreateRequest
        {
            WorldId = 1,
            AccountId = accountId + 101,
            RequestId = Guid.NewGuid().ToString("N"),
            Character = new CharacterCreateData
            {
                Nickname = "Invalid",
                BodyType = byte.MaxValue,
                ClassCode = byte.MaxValue,
                Eye = typedDefaults.Eye,
                HairStyle = typedDefaults.HairStyle,
                Mustache = typedDefaults.Mustache,
                Cloak = typedDefaults.Cloak,
                Pants = typedDefaults.Pants,
                Dress = typedDefaults.Dress,
                Armor = typedDefaults.Armor,
                Helmet = typedDefaults.Helmet,
            },
        }, CancellationToken.None);
        Require(invalidIdentity.Result == (int)CharacterServiceResult.InvalidRequest,
            "constraint: invalid character body/class code was accepted.");

        var caseUpper = await CreateCharacterAsync(firstWorld, 1, accountId + 1, "CaseA");
        var caseLower = await CreateCharacterAsync(firstWorld, 1, accountId + 2, "casea");
        Require(caseUpper > 0 && caseLower > 0, "constraint: case-sensitive nickname contract failed.");

        var concurrentRequests = Enumerable.Range(0, 4)
            .Select(index => CreateCharacterAsync(firstWorld, 1, accountId + 10 + index, $"P{index}{Guid.NewGuid():N}"[..8]));
        var concurrentIds = await Task.WhenAll(concurrentRequests);
        Require(concurrentIds.All(id => id > 0) && concurrentIds.Distinct().Count() == concurrentIds.Length,
            $"concurrency: parallel character IDs collided: {string.Join(',', concurrentIds)}");

        await VerifyRollbackAndConstraintsAsync(factory, dialect);
        await VerifyWriterAndReplayAsync(firstWorld, factory, dialect, first);
        await VerifyNpcContractAsync(options, dialect, factory);
        await VerifyContentContractsAsync(options, dialect, factory, accountId + 300);
        await VerifyHairStylesAsync(firstWorld, accountId + 500);
        await VerifyExpansionContractsAsync(options, dialect, factory, accountId + 700);
        await VerifyDatabaseFailureClassificationAsync(options, dialect, factory, accountId + 200);

        await using (var accountConnection = await factory.OpenAsync("Account"))
        {
            var marker = $"p{Guid.NewGuid():N}"[..13] + "@example.com";
            await ExecuteAsync(accountConnection,
                $"INSERT INTO {dialect.QuoteIdentifier("Account")} ({dialect.QuoteIdentifier("Email")},{dialect.QuoteIdentifier("SaltValue")},{dialect.QuoteIdentifier("HashedPassword")}) VALUES (@email,@salt,@hash)",
                ("@email", marker), ("@salt", new string('a', 64)), ("@hash", new string('b', 64)));
            await ReapplyMigrationsAsync(options);
            var preserved = await ScalarAsync(accountConnection,
                $"SELECT COUNT(*) FROM {dialect.QuoteIdentifier("Account")} WHERE {dialect.QuoteIdentifier("Email")}=@email", ("@email", marker));
            Require(Convert.ToInt32(preserved) == 1, "migration reapply: schema reapply did not preserve data.");
        }

        if (!includeRedis) return;
        using var redis = await ConnectionMultiplexer.ConnectAsync($"{LocalRedis.Endpoint},abortConnect=false,connectTimeout=2000");
        var redisKey = $"db03:{provider}:{Guid.NewGuid():N}";
        var redisDatabase = redis.GetDatabase();
        await redisDatabase.StringSetAsync(redisKey, "ok", TimeSpan.FromSeconds(30));
        Require(await redisDatabase.StringGetAsync(redisKey) == "ok", "redis: Redis remained unavailable with relational provider.");
        await redisDatabase.KeyDeleteAsync(redisKey);
    }

    private static CharacterRepository CreateCharacterRepository(
        RelationalDatabaseOptions source,
        IDatabaseDialect dialect,
        string gameLogicalName,
        int worldId)
    {
        return new CharacterRepository(
            new RelationalConnectionFactory(Options.Create(CreateWorldOptions(source, gameLogicalName))),
            dialect,
            new DbWorkerOptions { WorldId = worldId, WriterLeaseSeconds = 5 });
    }

    private static RelationalDatabaseOptions CreateWorldOptions(RelationalDatabaseOptions source, string gameLogicalName) => new()
    {
        Provider = source.Provider,
        DataDirectory = source.DataDirectory,
        Connections = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["Master"] = source.Connections["Master"],
            ["Game"] = source.Connections[gameLogicalName]
        }
    };

    private static async Task VerifyContentContractsAsync(RelationalDatabaseOptions source, IDatabaseDialect dialect,
        IRelationalConnectionFactory allConnections, long accountId)
    {
        var worldOptions = CreateWorldOptions(source, "Game1");
        worldOptions.Connections["Log"] = source.Connections["Log"];
        var connections = new RelationalConnectionFactory(Options.Create(worldOptions));
        // PostgreSQL의 첫 연결·계획 수립까지 포함해도 계약 시나리오 중 lease가 우연히 만료되지 않게 한다.
        var options = new DbWorkerOptions { WorldId = 1, WriterLeaseSeconds = 60, InventoryCapacity = 64 };
        var characters = new CharacterRepository(connections, dialect, options);
        var leftId = await CreateCharacterAsync(characters, 1, accountId, $"L{Guid.NewGuid():N}"[..8]);
        var rightId = await CreateCharacterAsync(characters, 1, accountId + 1, $"R{Guid.NewGuid():N}"[..8]);
        Require(leftId > 0 && rightId > 0, "content contract: content character setup failed.");

        var q = dialect.QuoteIdentifier;
        await using (var master = await allConnections.OpenAsync("Master"))
        {
            await ExecuteAsync(master, $"UPDATE {q("Item")} SET {q("Price")}=10,{q("Tradable")}=1 WHERE {q("Code")} IN (2101,2102)");
            await ExecuteAsync(master,
                $"INSERT INTO {q("Item")} ({q("Code")},{q("Type")},{q("Name")},{q("Hp")},{q("Mp")},{q("Tradable")},{q("Price")},{q("LimitLevel")},{q("Attack")},{q("Defence")},{q("ImageNumber")}) VALUES (2104,'Hat','Contract Hat',0,0,1,10,2,0,4,4)");
            await ExecuteAsync(master,
                $"INSERT INTO {q("Quest")} ({q("QuestId")},{q("Name")},{q("Kind")},{q("TargetId")},{q("TargetCount")},{q("RequiredLevel")},{q("RewardExp")},{q("RewardGold")},{q("RewardItemCode")},{q("Enabled")}) "
                + $"SELECT 7001,'Contract Quest',0,1,1,1,1,1,0,1 WHERE NOT EXISTS (SELECT 1 FROM {q("Quest")} WHERE {q("QuestId")}=7001)");
        }
        long leftItemId;
        long rightItemId;
        await using (var game = await allConnections.OpenAsync("Game1"))
        {
            await ExecuteAsync(game, $"UPDATE {q("Character")} SET {q("Gold")}=10 WHERE {q("CharacterId")} IN (@left,@right)",
                ("@left", leftId), ("@right", rightId));
            await ExecuteAsync(game, $"INSERT INTO {q("CharacterItem")} ({q("CharacterId")},{q("Code")},{q("Quantity")}) VALUES (@id,2101,1)", ("@id", leftId));
            await ExecuteAsync(game, $"INSERT INTO {q("CharacterItem")} ({q("CharacterId")},{q("Code")},{q("Quantity")}) VALUES (@id,2102,1)", ("@id", rightId));
            leftItemId = Convert.ToInt64(await ScalarAsync(game,
                $"SELECT {q("CharacterItemId")} FROM {q("CharacterItem")} WHERE {q("CharacterId")}=@id AND {q("Code")}=2101 ORDER BY {q("CharacterItemId")} DESC LIMIT 1", ("@id", leftId)));
            rightItemId = Convert.ToInt64(await ScalarAsync(game,
                $"SELECT {q("CharacterItemId")} FROM {q("CharacterItem")} WHERE {q("CharacterId")}=@id AND {q("Code")}=2102 ORDER BY {q("CharacterItemId")} DESC LIMIT 1", ("@id", rightId)));
        }

        using var contentLoggers = LoggerFactory.Create(builder => builder.AddConsole());
        var economy = new EconomyRepository(connections, dialect, options, contentLoggers.CreateLogger<EconomyRepository>());
        // 쓰기 트랜잭션이 실제로 Serializable로 도는지 DB에 묻는 시작 검사. 세 엔진 모두 통과해야 한다.
        await using (var isolationConnection = await allConnections.OpenAsync("Game1"))
            await dialect.VerifyWriteIsolationAsync(isolationConnection);

        // 거래 정산은 두 캐릭터 모두의 writer lease(주인·epoch)를 확인한다. 정산 전에 둘 다 lease를 잡는다.
        var owner = "field:v07";
        var acquired = await characters.AcquireAsync(new RuntimeAcquireRequest
        {
            WorldId = 1, CharacterId = leftId, OwnerId = owner, RequestId = Guid.NewGuid().ToString("N"),
        }, CancellationToken.None);
        Require(acquired.Result == 0 && acquired.Data is not null, "content contract: runtime acquire failed.");
        var ownerEpoch = acquired.Data!.OwnerEpoch;
        var rightOwner = "field:v07-right";
        var rightAcquired = await characters.AcquireAsync(new RuntimeAcquireRequest
        {
            WorldId = 1, CharacterId = rightId, OwnerId = rightOwner, RequestId = Guid.NewGuid().ToString("N"),
        }, CancellationToken.None);
        Require(rightAcquired.Result == 0 && rightAcquired.Data is not null, "content contract: right runtime acquire failed.");
        var rightEpoch = rightAcquired.Data!.OwnerEpoch;
        TradeSettleRequestData Trade(long leftCharacter, long leftItem, long rightCharacter, long rightItem, long leftGold = 0, long rightGold = 0, string? commandId = null)
        {
            var leftIsLeft = leftCharacter == leftId;
            return new TradeSettleRequestData
            {
                WorldId = 1, CommandId = commandId ?? Guid.NewGuid().ToString("N"),
                LeftCharacterId = leftCharacter, LeftOwnerId = leftIsLeft ? owner : rightOwner, LeftOwnerEpoch = leftIsLeft ? ownerEpoch : rightEpoch,
                LeftCharacterItemId = leftItem, LeftGold = leftGold,
                RightCharacterId = rightCharacter, RightOwnerId = leftIsLeft ? rightOwner : owner, RightOwnerEpoch = leftIsLeft ? rightEpoch : ownerEpoch,
                RightCharacterItemId = rightItem, RightGold = rightGold,
            };
        }

        // lease를 잃은(epoch가 낡은) Field의 정산은 거절된다. 낡은 Field가 새 writer의 캐릭터를 바꾸면 안 된다.
        var staleTrade = Trade(leftId, leftItemId, rightId, rightItemId);
        staleTrade.LeftOwnerEpoch = ownerEpoch + 100;
        var staleResult = await economy.TradeSettleAsync(staleTrade, CancellationToken.None);
        Require(staleResult.Result == (int)EconomyResult.Unavailable, $"content contract: stale-epoch trade was settled. Result={staleResult.Result}");

        var tradeA = economy.TradeSettleAsync(Trade(leftId, leftItemId, rightId, rightItemId), CancellationToken.None);
        var tradeB = economy.TradeSettleAsync(Trade(rightId, rightItemId, leftId, leftItemId), CancellationToken.None);
        var trades = await Task.WhenAll(tradeA, tradeB);
        Require(trades.Count(result => result.Result == 0) == 1
            && trades.Count(result => result.Result == (int)EconomyResult.NotFound) == 1,
            $"content contract: trade lock/order contract failed: {string.Join(',', trades.Select(result => result.Result))}");

        // 귀속(Tradable=0) 아이템은 거래에 내놓을 수 없다. 위 거래로 2101은 오른쪽 캐릭터 소유가 됐다.
        long boundItemId;
        await using (var game = await allConnections.OpenAsync("Game1"))
        {
            await ExecuteAsync(game, $"INSERT INTO {q("CharacterItem")} ({q("CharacterId")},{q("Code")},{q("Quantity")}) VALUES (@id,2103,1)", ("@id", leftId));
            boundItemId = Convert.ToInt64(await ScalarAsync(game,
                $"SELECT {q("CharacterItemId")} FROM {q("CharacterItem")} WHERE {q("CharacterId")}=@id AND {q("Code")}=2103 ORDER BY {q("CharacterItemId")} DESC LIMIT 1", ("@id", leftId)));
        }
        var boundTrade = await economy.TradeSettleAsync(Trade(leftId, boundItemId, rightId, leftItemId), CancellationToken.None);
        Require(boundTrade.Result == (int)EconomyResult.NotFound, $"content contract: bound item was tradable. Result={boundTrade.Result}");

        // 같은 CommandId로 정산을 다시 보내면(응답 유실 뒤 재전송) 영수증이 첫 결과를 재생한다. 골드가 두 번 오가지 않는다.
        var goldCommand = Guid.NewGuid().ToString("N");
        var goldTrade = await economy.TradeSettleAsync(Trade(leftId, 0, rightId, 0, leftGold: 0, rightGold: 2, commandId: goldCommand), CancellationToken.None);
        var goldReplay = await economy.TradeSettleAsync(Trade(leftId, 0, rightId, 0, leftGold: 0, rightGold: 2, commandId: goldCommand), CancellationToken.None);
        Require(goldTrade.Result == 0 && goldReplay.Result == 0, $"content contract: gold trade or its replay failed. Results={goldTrade.Result},{goldReplay.Result}");
        await using (var game = await allConnections.OpenAsync("Game1"))
        {
            // 두 캐릭터 모두 시작 골드 10. right가 left에게 2를 주면 left 12, right 8.
            Require(Convert.ToInt64(await ScalarAsync(game, $"SELECT {q("Gold")} FROM {q("Character")} WHERE {q("CharacterId")}=@id", ("@id", leftId))) == 12
                && Convert.ToInt64(await ScalarAsync(game, $"SELECT {q("Gold")} FROM {q("Character")} WHERE {q("CharacterId")}=@id", ("@id", rightId))) == 8,
                "content contract: replayed gold trade moved gold more than once.");

            // Character.Gold >= 0 제약. 세 엔진 모두 음수를 거절해야 한다.
            var negativeRejected = false;
            try { await ExecuteAsync(game, $"UPDATE {q("Character")} SET {q("Gold")}=-5 WHERE {q("CharacterId")}=@id", ("@id", leftId)); }
            catch (Exception) { negativeRejected = true; }
            Require(negativeRejected, "content contract: negative Character.Gold was accepted by the database.");

            // 가산 오버플로: long 범위를 넘기는 거래는 조용히 음수로 돌지 않고 GoldLimit으로 거절되며 골드는 그대로다.
            await ExecuteAsync(game, $"UPDATE {q("Character")} SET {q("Gold")}=9223372036854775800 WHERE {q("CharacterId")}=@id", ("@id", leftId));
            var overflow = await economy.TradeSettleAsync(Trade(leftId, 0, rightId, 0, leftGold: 0, rightGold: 8), CancellationToken.None);
            Require(overflow.Result == (int)EconomyResult.GoldLimit
                && Convert.ToInt64(await ScalarAsync(game, $"SELECT {q("Gold")} FROM {q("Character")} WHERE {q("CharacterId")}=@id", ("@id", leftId))) == 9223372036854775800,
                $"content contract: gold overflow was not rejected. Result={overflow.Result}");
            await ExecuteAsync(game, $"UPDATE {q("Character")} SET {q("Gold")}=12 WHERE {q("CharacterId")}=@id", ("@id", leftId));
        }

        var purchases = await Task.WhenAll(
            economy.ShopAsync(new ShopCommandRequestData { WorldId = 1, CharacterId = leftId, OwnerId = owner, OwnerEpoch = ownerEpoch, CommandId = Guid.NewGuid().ToString("N"), Command = (byte)ShopCommand.Buy, ItemCode = 2104, Quantity = 1, ServiceId = 102 }, CancellationToken.None),
            economy.ShopAsync(new ShopCommandRequestData { WorldId = 1, CharacterId = leftId, OwnerId = owner, OwnerEpoch = ownerEpoch, CommandId = Guid.NewGuid().ToString("N"), Command = (byte)ShopCommand.Buy, ItemCode = 2104, Quantity = 1, ServiceId = 102 }, CancellationToken.None));
        Require(purchases.Count(result => result.Result == 0) == 1
            && purchases.Count(result => result.Result == (int)EconomyResult.NotEnoughGold) == 1,
            $"content contract: concurrent shop purchase spent gold more than once. Results={string.Join(',', purchases.Select(result => result.Result))}");

        var sent = await economy.MailSendAsync(new MailSendRequestData
        {
            WorldId = 1, CharacterId = leftId, CommandId = Guid.NewGuid().ToString("N"), SenderName = "ops",
            Title = "contract", Body = "v07", Gold = 5, ExpiresInDays = 1,
        }, CancellationToken.None);
        var mail = (await economy.MailListAsync(new MailListRequestData { WorldId = 1, CharacterId = leftId }, CancellationToken.None))
            .Data!.Mails.Single(entry => entry.Title == "contract");
        var claims = await Task.WhenAll(
            economy.MailClaimAsync(new MailClaimRequestData { WorldId = 1, CharacterId = leftId, MailId = mail.MailId, OwnerId = owner, OwnerEpoch = ownerEpoch, CommandId = Guid.NewGuid().ToString("N") }, CancellationToken.None),
            economy.MailClaimAsync(new MailClaimRequestData { WorldId = 1, CharacterId = leftId, MailId = mail.MailId, OwnerId = owner, OwnerEpoch = ownerEpoch, CommandId = Guid.NewGuid().ToString("N") }, CancellationToken.None));
        Require(sent.Result == 0 && claims.Count(result => result.Result == 0) == 1
            && claims.Count(result => result.Result == (int)EconomyResult.AlreadyClaimed) == 1,
            $"content contract: mail claim was not exactly once. Sent={sent.Result} Claims={string.Join(',', claims.Select(result => result.Result))}");

        var social = new SocialRepository(connections, dialect);
        var friend = await social.ExecuteAsync(new SocialCommandRequestData
        {
            WorldId = 1, CharacterId = leftId, Command = (byte)SocialCommand.FriendAdd,
            Target = (await characters.ListAsync(accountId + 1, CancellationToken.None)).Data!.Characters.Single().Nickname,
        }, CancellationToken.None);
        Require(friend.Result == 0 && friend.Data!.Friends.Single().CharacterId == rightId,
            "content contract: symmetric friend transaction failed.");

        var removedFriend = await social.ExecuteAsync(new SocialCommandRequestData
        {
            WorldId = 1, CharacterId = leftId, Command = (byte)SocialCommand.FriendRemove,
            Target = (await characters.ListAsync(accountId + 1, CancellationToken.None)).Data!.Characters.Single().Nickname,
        }, CancellationToken.None);
        Require(removedFriend.Result == 0, "content contract: friend rollback setup failed.");
        await using (var game = await allConnections.OpenAsync("Game1"))
        {
            await ExecuteAsync(game,
                $"INSERT INTO {q("Friend")} ({q("CharacterId")},{q("FriendCharacterId")},{q("CreatedAtUnixMs")}) VALUES (@right,@left,0)",
                ("@right", rightId), ("@left", leftId));
        }
        var asymmetricDuplicate = await social.ExecuteAsync(new SocialCommandRequestData
        {
            WorldId = 1, CharacterId = leftId, Command = (byte)SocialCommand.FriendAdd,
            Target = (await characters.ListAsync(accountId + 1, CancellationToken.None)).Data!.Characters.Single().Nickname,
        }, CancellationToken.None);
        await using (var game = await allConnections.OpenAsync("Game1"))
        {
            var forwardRows = await ScalarAsync(game,
                $"SELECT COUNT(*) FROM {q("Friend")} WHERE {q("CharacterId")}=@left AND {q("FriendCharacterId")}=@right",
                ("@left", leftId), ("@right", rightId));
            Require(asymmetricDuplicate.Result == (int)SocialResult.AlreadyExists && Convert.ToInt32(forwardRows) == 0,
                "content contract: friend second-insert failure left a one-way friendship.");
        }

        await using (var game = await allConnections.OpenAsync("Game1"))
        {
            await ExecuteAsync(game,
                $"UPDATE {q("CharacterRuntime")} SET {q("OwnerId")}='dead-field',{q("LeaseExpiresAtUnixMs")}=0 WHERE {q("CharacterId")}=@id",
                ("@id", rightId));
        }
        var gm = new GmRepository(connections, dialect, options, contentLoggers.CreateLogger<GmRepository>());
        var transfer = await gm.TransferCharacterAsync(new GmCharacterTransferRequest
        {
            WorldId = 1, CharacterId = rightId, TargetAccountId = accountId + 2,
            RequestId = Guid.NewGuid().ToString("N"), Reason = "v07",
        }, CancellationToken.None);
        Require(transfer.Result == 0, $"content contract: expired lease blocked GM transfer. Result={transfer.Result}");

        var anomalies = new AnomalyRepository(connections, dialect, NullLogger<AnomalyRepository>.Instance);
        var report = new AnomalyReportRequest { WorldId = 1, AccountId = accountId, CharacterId = leftId, Kind = "v07-race" };
        var reported = await Task.WhenAll(anomalies.ReportAsync(report, CancellationToken.None), anomalies.ReportAsync(report, CancellationToken.None));
        Require(reported.All(result => result), "content contract: concurrent anomaly upsert failed.");
        await using (var log = await allConnections.OpenAsync("Log"))
        {
            var occurrences = await ScalarAsync(log,
                $"SELECT {q("Occurrences")} FROM {q("AnomalyReport")} WHERE {q("WorldId")}=1 AND {q("CharacterId")}=@id AND {q("Kind")}='v07-race'",
                ("@id", leftId));
            Require(Convert.ToInt32(occurrences) == 2, "content contract: anomaly occurrences were not accumulated.");
        }

        var quests = new QuestRepository(connections, dialect, options);
        var acceptedQuest = await quests.AcceptAsync(new QuestCommandRequestData
        {
            WorldId = 1, CharacterId = leftId, QuestId = 7001, CommandId = Guid.NewGuid().ToString("N"),
            OwnerId = owner, OwnerEpoch = ownerEpoch,
        }, CancellationToken.None);
        Require(acceptedQuest.Result == 0, "content contract: quest accept contract failed.");
        var combat = new CombatRepository(connections, dialect, options, quests);
        Require((await combat.CatalogAsync(CancellationToken.None)).Result == 0, "content contract: combat repository contract failed.");

        var grantRequest = new GmItemGrantRequest
        {
            WorldId = 1, CharacterId = leftId, ItemCode = 2101, Quantity = 1,
            RequestId = Guid.NewGuid().ToString("N"), Reason = "v07",
        };
        var firstGrant = await gm.GrantItemAsync(grantRequest, CancellationToken.None);
        var replayedGrant = await gm.GrantItemAsync(grantRequest, CancellationToken.None);
        Require(firstGrant.Result == 0 && replayedGrant.Result == 0 && firstGrant.RequestId == replayedGrant.RequestId,
            "content contract: GM grant receipt replay failed.");
    }

    private static async Task VerifyHairStylesAsync(CharacterRepository repository, long accountId)
    {
        var defaults = (await repository.DefaultsAsync(CancellationToken.None)).Data!;
        Require(defaults.HairStyles.Length == 5, "Hair style choices were not loaded.");
        foreach (var hair in defaults.HairStyles)
        {
            var request = new CharacterCreateRequest
            {
                WorldId = 1, AccountId = accountId + hair.ImageNumber, RequestId = Guid.NewGuid().ToString("N"),
                Character = new CharacterCreateData
                {
                    Nickname = $"Hair{hair.ImageNumber}", HairStyle = hair.Code, Eye = defaults.Eye,
                    Armor = defaults.Armor, Helmet = defaults.Helmet, Cloak = defaults.Cloak,
                    Dress = defaults.Dress, Pants = defaults.Pants, Mustache = defaults.Mustache,
                },
            };
            var created = await repository.CreateAsync(request, CancellationToken.None);
            Require(created.Result == 0, "Hair style character creation failed.");
            var replay = await repository.CreateAsync(request, CancellationToken.None);
            Require(replay.Result == 0 && replay.Data == created.Data, "Hair creation replay was not idempotent.");
            var list = await repository.ListAsync(request.AccountId, CancellationToken.None);
            Require(list.Data!.Looks.Single().HairStyle == hair.Code, "Saved hair code was not retained.");
            var equipment = await repository.LoadEquipmentAsync(new EquipmentLoadRequest { WorldId = 1, CharacterId = created.Data }, CancellationToken.None);
            Require(equipment.Result == 0 && equipment.Data!.Appearance.HairStyle == hair.ImageNumber, "Hair appearance did not resolve the saved code.");
            request.RequestId = Guid.NewGuid().ToString("N");
            request.Character.HairStyle = 2101; // 모자는 존재하는 코드지만 머리 외형으로는 허용하지 않는다.
            Require((await repository.CreateAsync(request, CancellationToken.None)).Result == (int)CharacterServiceResult.InvalidRequest,
                "Non-hair item code was accepted as a hairstyle.");
        }
    }

    private static async Task<long> CreateCharacterAsync(CharacterRepository repository, int worldId, long accountId, string nickname,
        byte bodyType = (byte)CharacterBodyType.Male, byte classCode = (byte)CharacterClassCode.Warrior)
    {
        var created = await CreateCharacterResponseAsync(repository, worldId, accountId, nickname, bodyType, classCode);
        return created.Result == 0 ? created.Data : 0;
    }

    private static async Task<CharacterServiceResponse<long>> CreateCharacterResponseAsync(CharacterRepository repository, int worldId,
        long accountId, string nickname, byte bodyType = (byte)CharacterBodyType.Male, byte classCode = (byte)CharacterClassCode.Warrior)
    {
        var defaults = await repository.DefaultsAsync(CancellationToken.None);
        Require(defaults.Result == 0 && defaults.Data is not null, "seed data: defaults contract failed.");
        var request = new CharacterCreateRequest
        {
            WorldId = worldId,
            AccountId = accountId,
            RequestId = Guid.NewGuid().ToString("N"),
            Character = new CharacterCreateData
            {
                Nickname = nickname,
                BodyType = bodyType,
                ClassCode = classCode,
                Eye = defaults.Data!.Eye,
                HairStyle = defaults.Data.HairStyle,
                Mustache = defaults.Data.Mustache,
                Cloak = defaults.Data.Cloak,
                Pants = defaults.Data.Pants,
                Dress = defaults.Data.Dress,
                Armor = defaults.Data.Armor,
                Helmet = defaults.Data.Helmet
            }
        };
        return await repository.CreateAsync(request, CancellationToken.None);
    }

    private static async Task VerifyRollbackAndConstraintsAsync(IRelationalConnectionFactory factory, IDatabaseDialect dialect)
    {
        var q = dialect.QuoteIdentifier;
        await using var connection = await factory.OpenAsync("Game1");
        await using (var transaction = await dialect.BeginWriteTransactionAsync(connection))
        {
            var nickname = $"R{Guid.NewGuid():N}"[..8];
            await ExecuteAsync(connection,
                $"INSERT INTO {q("Character")} ({q("AccountId")},{q("Nickname")},{q("Exp")},{q("Level")},{q("Hp")},{q("Mp")},{q("LocationX")},{q("LocationY")},{q("Gold")}) VALUES (9001,@name,0,1,100,50,1,1,0)",
                transaction, ("@name", nickname));
            await transaction.RollbackAsync();
            var count = await ScalarAsync(connection,
                $"SELECT COUNT(*) FROM {q("Character")} WHERE {q("Nickname")}=@name", ("@name", nickname));
            Require(Convert.ToInt32(count) == 0, "transaction: transaction rollback failed.");
        }

        var foreignKeyRejected = false;
        try
        {
            await ExecuteAsync(connection,
                $"INSERT INTO {q("CharacterLook")} ({q("CharacterId")},{q("Dress")},{q("Pants")},{q("Eye")},{q("HairStyle")},{q("Mustache")},{q("Cloak")},{q("Helmet")},{q("Armor")}) VALUES (-1,1,1,1,1,1,1,1,1)");
        }
        catch (DbException)
        {
            foreignKeyRejected = true;
        }

        Require(foreignKeyRejected, "transaction: foreign key violation was accepted.");

        var invalidFlagRejected = false;
        try
        {
            await ExecuteAsync(connection,
                $"INSERT INTO {q("NpcSpawn")} ({q("NpcId")},{q("MapId")},{q("SpawnX")},{q("SpawnY")},{q("PatrolX")},{q("PatrolY")},{q("MoveSpeed")},{q("Enabled")}) VALUES (9999,1,1,1,1,1,1,2)");
        }
        catch (DbException)
        {
            invalidFlagRejected = true;
        }

        Require(invalidFlagRejected, "constraint: invalid flag was accepted.");
    }

    private static async Task VerifyWriterAndReplayAsync(
        CharacterRepository repository,
        IRelationalConnectionFactory factory,
        IDatabaseDialect dialect,
        long characterId)
    {
        var acquireRequest = new RuntimeAcquireRequest
        {
            WorldId = 1,
            CharacterId = characterId,
            OwnerId = "db03:first",
            RequestId = Guid.NewGuid().ToString("N")
        };
        var competition = await Task.WhenAll(
            repository.AcquireAsync(acquireRequest, CancellationToken.None),
            repository.AcquireAsync(new RuntimeAcquireRequest
            {
                WorldId = 1,
                CharacterId = characterId,
                OwnerId = "db03:competitor",
                RequestId = Guid.NewGuid().ToString("N")
            }, CancellationToken.None));
        Require(competition.Count(result => result.Result == 0) == 1, "writer lease: writer competition did not select one owner.");
        var acquired = competition.Single(result => result.Result == 0).Data!;
        var owner = competition[0].Result == 0 ? "db03:first" : "db03:competitor";

        var requestId = Guid.NewGuid().ToString("N");
        var save = new RuntimeSaveRequest
        {
            WorldId = 1,
            CharacterId = characterId,
            OwnerId = owner,
            OwnerEpoch = acquired.OwnerEpoch,
            ExpectedVersion = acquired.StateVersion,
            MapId = 2,
            PositionX = 592,
            PositionY = 640,
            RequestId = requestId
        };
        var concurrentReplay = await Task.WhenAll(
            repository.SaveAsync(save, CancellationToken.None),
            repository.SaveAsync(save, CancellationToken.None));
        Require(concurrentReplay.All(result => result.Result == 0)
                && concurrentReplay.Select(result => result.Data?.StateVersion).Distinct().Count() == 1,
            $"idempotency: concurrent save replay changed the result: {string.Join(',', concurrentReplay.Select(result => $"{result.Result}:{result.Data?.StateVersion}"))}");
        var saved = concurrentReplay[0];
        var replayed = await repository.SaveAsync(save, CancellationToken.None);
        Require(replayed.Result == 0 && saved.Data?.StateVersion == replayed.Data?.StateVersion,
            "idempotency: committed save replay changed the result.");

        var conflict = await repository.SaveAsync(new RuntimeSaveRequest
        {
            WorldId = save.WorldId,
            CharacterId = save.CharacterId,
            OwnerId = save.OwnerId,
            OwnerEpoch = save.OwnerEpoch,
            ExpectedVersion = save.ExpectedVersion,
            MapId = save.MapId,
            PositionX = save.PositionX + 1,
            PositionY = save.PositionY,
            RequestId = save.RequestId
        }, CancellationToken.None);
        Require(conflict.Result == (int)CharacterServiceResult.RequestConflict, "idempotency: request payload conflict was not rejected.");

        await VerifyEquipmentContractAsync(repository, factory, dialect, characterId, owner, acquired.OwnerEpoch);

        await using var connection = await factory.OpenAsync("Game1");
        var q = dialect.QuoteIdentifier;
        await ExecuteAsync(connection,
            $"UPDATE {q("CharacterRuntime")} SET {q("LeaseExpiresAtUnixMs")}=0 WHERE {q("CharacterId")}=@id", ("@id", characterId));
        var replacement = await repository.AcquireAsync(new RuntimeAcquireRequest
        {
            WorldId = 1,
            CharacterId = characterId,
            OwnerId = "db03:replacement",
            RequestId = Guid.NewGuid().ToString("N")
        }, CancellationToken.None);
        Require(replacement.Result == 0 && replacement.Data!.OwnerEpoch > acquired.OwnerEpoch, "lease takeover: expired writer was not replaced.");
        var staleSave = await repository.SaveAsync(new RuntimeSaveRequest
        {
            WorldId = save.WorldId,
            CharacterId = save.CharacterId,
            OwnerId = owner,
            OwnerEpoch = acquired.OwnerEpoch,
            ExpectedVersion = saved.Data!.StateVersion,
            MapId = 1,
            PositionX = 100,
            PositionY = 100,
            RequestId = Guid.NewGuid().ToString("N")
        }, CancellationToken.None);
        Require(staleSave.Result == (int)CharacterServiceResult.VersionConflict, "writer lease: stale writer save was accepted.");
        await repository.ReleaseAsync(new RuntimeLeaseRequest
        {
            WorldId = 1,
            CharacterId = characterId,
            OwnerId = owner,
            OwnerEpoch = acquired.OwnerEpoch,
            RequestId = Guid.NewGuid().ToString("N")
        }, CancellationToken.None);
        var ownerAfterStaleRelease = Convert.ToString(await ScalarAsync(connection,
            $"SELECT {q("OwnerId")} FROM {q("CharacterRuntime")} WHERE {q("CharacterId")}=@id", ("@id", characterId)));
        Require(ownerAfterStaleRelease == "db03:replacement", "writer lease: stale release changed the current owner.");

        // 같은 OwnerId가 시한이 지난 뒤 다시 acquire하면 epoch만 낡은 저장이 남는다(재시작한 Field가 옛 인스턴스의 저장을 거절하는 경우).
        // OwnerId가 달라지는 위 경우와 달리 이 경우는 OwnerEpoch 조건만이 막는다.
        await ExecuteAsync(connection,
            $"UPDATE {q("CharacterRuntime")} SET {q("LeaseExpiresAtUnixMs")}=0 WHERE {q("CharacterId")}=@id", ("@id", characterId));
        var sameOwnerAgain = await repository.AcquireAsync(new RuntimeAcquireRequest
        {
            WorldId = 1,
            CharacterId = characterId,
            OwnerId = "db03:replacement",
            RequestId = Guid.NewGuid().ToString("N")
        }, CancellationToken.None);
        Require(sameOwnerAgain.Result == 0 && sameOwnerAgain.Data!.OwnerEpoch > replacement.Data!.OwnerEpoch,
            "writer lease: same owner re-acquire did not raise the epoch.");
        var staleEpochSave = await repository.SaveAsync(new RuntimeSaveRequest
        {
            WorldId = save.WorldId,
            CharacterId = save.CharacterId,
            OwnerId = "db03:replacement",
            OwnerEpoch = replacement.Data!.OwnerEpoch,
            ExpectedVersion = sameOwnerAgain.Data!.StateVersion,
            MapId = 1,
            PositionX = 100,
            PositionY = 100,
            RequestId = Guid.NewGuid().ToString("N")
        }, CancellationToken.None);
        Require(staleEpochSave.Result == (int)CharacterServiceResult.VersionConflict,
            "writer lease: save with a stale epoch from the same owner was accepted.");
    }

    private static async Task VerifyEquipmentContractAsync(CharacterRepository repository, IRelationalConnectionFactory factory,
        IDatabaseDialect dialect, long characterId, string owner, long ownerEpoch)
    {
        var loaded = await repository.LoadEquipmentAsync(new EquipmentLoadRequest { WorldId = 1, CharacterId = characterId }, CancellationToken.None);
        Require(loaded.Result == 0 && loaded.Data is { Items.Length: 21, Equipped.Length: 7 }
                && loaded.Data.Appearance.Weapon == 1,
            "seed data: equipment load/default contract failed.");
        var weaponSlot = loaded.Data!.Equipped.Single(value => value.Slot == (byte)EquipmentSlotCode.Weapon);
        var mageWeapon = loaded.Data.Items.Single(value => value.Slot == (byte)EquipmentSlotCode.Weapon && value.ResourceVariant == 2);
        var command = new EquipmentSaveRequest
        {
            WorldId = 1,
            CharacterId = characterId,
            CommandId = Guid.NewGuid().ToString("N"),
            OwnerId = owner,
            OwnerEpoch = ownerEpoch,
            Slot = (byte)EquipmentSlotCode.Weapon,
            CharacterItemId = mageWeapon.CharacterItemId,
            ExpectedVersion = weaponSlot.Version,
        };
        var concurrent = await Task.WhenAll(repository.ChangeEquipmentAsync(command, CancellationToken.None),
            repository.ChangeEquipmentAsync(command, CancellationToken.None));
        Require(concurrent.All(value => value.Result == 0 && value.Data?.Appearance.Weapon == 2)
                && concurrent.Select(value => value.Data!.Equipped.Single(slot => slot.Slot == command.Slot).Version).Distinct().Count() == 1,
            $"idempotency: equipment command replay was not idempotent: {string.Join(',', concurrent.Select(value => $"{value.Result}:{value.Data?.Appearance.Weapon}:{value.Data?.Equipped.SingleOrDefault(slot => slot.Slot == command.Slot)?.Version}"))}");
        var replay = await repository.ChangeEquipmentAsync(command, CancellationToken.None);
        Require(replay.Result == 0 && replay.Data?.Appearance.Weapon == 2, "idempotency: equipment replay changed its result.");

        var conflict = await repository.ChangeEquipmentAsync(new EquipmentSaveRequest
        {
            WorldId = command.WorldId, CharacterId = command.CharacterId, CommandId = command.CommandId,
            OwnerId = command.OwnerId, OwnerEpoch = command.OwnerEpoch, Slot = command.Slot,
            CharacterItemId = 0, ExpectedVersion = command.ExpectedVersion,
        }, CancellationToken.None);
        Require(conflict.Result == (int)CharacterServiceResult.RequestConflict, "idempotency: equipment payload conflict was accepted.");

        var stale = await repository.ChangeEquipmentAsync(new EquipmentSaveRequest
        {
            WorldId = 1, CharacterId = characterId, CommandId = Guid.NewGuid().ToString("N"), OwnerId = owner,
            OwnerEpoch = ownerEpoch, Slot = command.Slot, CharacterItemId = 0, ExpectedVersion = weaponSlot.Version,
        }, CancellationToken.None);
        Require(stale.Result == (int)CharacterServiceResult.VersionConflict, "writer lease: stale equipment version was accepted.");

        var wrongOwner = await repository.ChangeEquipmentAsync(new EquipmentSaveRequest
        {
            WorldId = 1, CharacterId = characterId, CommandId = Guid.NewGuid().ToString("N"), OwnerId = "wrong-owner",
            OwnerEpoch = ownerEpoch, Slot = command.Slot, CharacterItemId = 0, ExpectedVersion = weaponSlot.Version + 1,
        }, CancellationToken.None);
        Require(wrongOwner.Result == (int)CharacterServiceResult.OwnershipMismatch, "writer lease: equipment owner mismatch was accepted.");

        var wrongSlot = await repository.ChangeEquipmentAsync(new EquipmentSaveRequest
        {
            WorldId = 1, CharacterId = characterId, CommandId = Guid.NewGuid().ToString("N"), OwnerId = owner,
            OwnerEpoch = ownerEpoch, Slot = (byte)EquipmentSlotCode.Hat, CharacterItemId = mageWeapon.CharacterItemId,
            ExpectedVersion = loaded.Data.Equipped.Single(value => value.Slot == (byte)EquipmentSlotCode.Hat).Version,
        }, CancellationToken.None);
        Require(wrongSlot.Result == (int)CharacterServiceResult.InvalidRequest, "constraint: equipment slot mismatch was accepted.");

        var hatSlot = loaded.Data.Equipped.Single(value => value.Slot == (byte)EquipmentSlotCode.Hat);
        var unowned = await repository.ChangeEquipmentAsync(new EquipmentSaveRequest
        {
            WorldId = 1, CharacterId = characterId, CommandId = Guid.NewGuid().ToString("N"), OwnerId = owner,
            OwnerEpoch = ownerEpoch, Slot = (byte)EquipmentSlotCode.Hat, CharacterItemId = long.MaxValue,
            ExpectedVersion = hatSlot.Version,
        }, CancellationToken.None);
        Require(unowned.Result == (int)CharacterServiceResult.InvalidRequest, "constraint: unowned equipment item was accepted.");

        var alternateHat = loaded.Data.Items.First(value => value.Slot == (byte)EquipmentSlotCode.Hat
            && value.CharacterItemId != hatSlot.CharacterItemId);
        await using (var connection = await factory.OpenAsync("Game1"))
        {
            await ExecuteAsync(connection,
                $"UPDATE {dialect.QuoteIdentifier("Character")} SET {dialect.QuoteIdentifier("Level")}=0 WHERE {dialect.QuoteIdentifier("CharacterId")}=@id",
                ("@id", characterId));
        }
        var levelLimited = await repository.ChangeEquipmentAsync(new EquipmentSaveRequest
        {
            WorldId = 1, CharacterId = characterId, CommandId = Guid.NewGuid().ToString("N"), OwnerId = owner,
            OwnerEpoch = ownerEpoch, Slot = (byte)EquipmentSlotCode.Hat, CharacterItemId = alternateHat.CharacterItemId,
            ExpectedVersion = hatSlot.Version,
        }, CancellationToken.None);
        Require(levelLimited.Result == (int)CharacterServiceResult.InvalidRequest, "constraint: equipment level limit was ignored.");
        await using (var connection = await factory.OpenAsync("Game1"))
        {
            await ExecuteAsync(connection,
                $"UPDATE {dialect.QuoteIdentifier("Character")} SET {dialect.QuoteIdentifier("Level")}=1 WHERE {dialect.QuoteIdentifier("CharacterId")}=@id",
                ("@id", characterId));
        }

        var restored = await repository.LoadEquipmentAsync(new EquipmentLoadRequest { WorldId = 1, CharacterId = characterId }, CancellationToken.None);
        Require(restored.Result == 0 && restored.Data?.Appearance.Weapon == 2, "seed data: equipment change was not restored.");
    }

    private static async Task VerifyNpcContractAsync(
        RelationalDatabaseOptions source,
        IDatabaseDialect dialect,
        IRelationalConnectionFactory factory)
    {
        var npcOptions = new RelationalDatabaseOptions
        {
            Provider = source.Provider,
            DataDirectory = source.DataDirectory,
            Connections = new Dictionary<string, string> { ["Game"] = source.Connections["Game1"] }
        };
        var repository = new NpcRepository(
            new RelationalConnectionFactory(Options.Create(npcOptions)),
            dialect,
            new DbWorkerOptions { WorldId = 1, WriterLeaseSeconds = 5 });
        var owner = await repository.AcquireAsync(new NpcLeaseRequest
        {
            WorldId = 1,
            MapId = 1,
            OwnerId = "npc:db03",
            RequestId = Guid.NewGuid().ToString("N")
        }, CancellationToken.None);
        var competitor = await repository.AcquireAsync(new NpcLeaseRequest
        {
            WorldId = 1,
            MapId = 1,
            OwnerId = "npc:competitor",
            RequestId = Guid.NewGuid().ToString("N")
        }, CancellationToken.None);
        Require(owner.Result == 0 && competitor.Result == (int)CharacterServiceResult.Busy, "writer lease: NPC owner competition failed.");

        var failedBatch = await repository.SaveAsync(new NpcSaveRequest
        {
            WorldId = 1,
            MapId = 1,
            OwnerId = "npc:db03",
            OwnerEpoch = owner.Data!.OwnerEpoch,
            RequestId = Guid.NewGuid().ToString("N"),
            Npcs =
            [
                new NpcStateData { NpcId = 101, PositionX = 400, PositionY = 640, PatrolTarget = 1, ExpectedVersion = 0 },
                new NpcStateData { NpcId = 999999, PositionX = 1, PositionY = 1, PatrolTarget = 0, ExpectedVersion = 0 }
            ]
        }, CancellationToken.None);
        Require(failedBatch.Result == (int)CharacterServiceResult.NotFound, "transaction: NPC batch failure was not reported.");
        var q = dialect.QuoteIdentifier;
        await using var connection = await factory.OpenAsync("Game1");
        var count = await ScalarAsync(connection,
            $"SELECT COUNT(*) FROM {q("NpcState")} WHERE {q("NpcId")}=101 AND {q("PositionX")}=400");
        Require(Convert.ToInt32(count) == 0, "transaction: NPC batch failure did not roll back.");
    }

    /// <summary>
    /// 리포지토리가 DB 예외를 분류해 나누는지 본다. 중복키는 재시도해도 같은 결과이므로 즉시 업무 오류가 되고,
    /// 잠금 경합은 재시도로 넘긴다.
    /// </summary>
    private static async Task VerifyDatabaseFailureClassificationAsync(
        RelationalDatabaseOptions source,
        IDatabaseDialect dialect,
        IRelationalConnectionFactory factory,
        long accountId)
    {
        var q = dialect.QuoteIdentifier;
        var duplicateLog = new CapturingLogger<CharacterRepository>();
        var repository = new CharacterRepository(
            new RelationalConnectionFactory(Options.Create(CreateWorldOptions(source, "Game1"))),
            dialect,
            new DbWorkerOptions { WorldId = 1, WriterLeaseSeconds = 5 },
            duplicateLog);
        var nickname = $"F{Guid.NewGuid():N}"[..8];
        Require(await CreateCharacterAsync(repository, 1, accountId, nickname) > 0, "error classification: duplicate key setup create failed.");

        var duplicateKind = DatabaseErrorKind.Other;
        await using (var connection = await factory.OpenAsync("Game1"))
        {
            try
            {
                await ExecuteAsync(connection,
                    $"INSERT INTO {q("Character")} ({q("AccountId")},{q("Nickname")},{q("Exp")},{q("Level")},{q("Hp")},{q("Mp")},{q("LocationX")},{q("LocationY")},{q("Gold")}) VALUES (9003,@name,0,1,100,50,1,1,0)",
                    ("@name", nickname));
            }
            catch (DbException exception)
            {
                duplicateKind = dialect.Classify(exception);
            }
        }

        Require(duplicateKind == DatabaseErrorKind.DuplicateKey, $"error classification: unique violation was classified as {duplicateKind}.");

        var duplicate = await CreateCharacterResponseAsync(repository, 1, accountId + 1, nickname);
        Require(duplicate.Result == (int)CharacterServiceResult.RequestConflict,
            $"error classification: duplicate nickname was not an immediate business error: {duplicate.Result}.");
        Require(duplicateLog.Contains(nameof(DatabaseErrorKind.DuplicateKey)), "error classification: duplicate key classification was not logged.");

        if (dialect.Provider != DatabaseProvider.Sqlite)
        {
            return;
        }

        // SQLite에서만 두 연결이 같은 파일을 동시에 쓰게 만들어 SQLITE_BUSY를 일으킨다.
        var fastFail = new FastFailSqliteConnectionFactory(CreateWorldOptions(source, "Game1"));
        var busyLog = new CapturingLogger<CharacterRepository>();
        var busyRepository = new CharacterRepository(fastFail, dialect,
            new DbWorkerOptions { WorldId = 1, WriterLeaseSeconds = 5 }, busyLog);
        var contended = await CreateCharacterAsync(busyRepository, 1, accountId + 2, $"B{Guid.NewGuid():N}"[..8]);
        Require(contended > 0, "error classification: lock contention setup create failed.");

        var busyKind = DatabaseErrorKind.Other;
        await using (var blocker = await factory.OpenAsync("Game1"))
        {
            await using var holding = await dialect.BeginWriteTransactionAsync(blocker);
            await using var blocked = await fastFail.OpenAsync("Game");
            try
            {
                await using var blockedTransaction = await dialect.BeginWriteTransactionAsync(blocked);
            }
            catch (DbException exception)
            {
                busyKind = dialect.Classify(exception);
            }

            await holding.RollbackAsync();
        }

        Require(busyKind == DatabaseErrorKind.Busy, $"error classification: SQLITE_BUSY was classified as {busyKind}.");

        // 첫 시도는 잠금 대기가 끝나 반드시 실패하고, 그 사이 경합이 풀리므로 재시도가 성공해야 한다.
        await using (var blocker = await factory.OpenAsync("Game1"))
        {
            var holding = await dialect.BeginWriteTransactionAsync(blocker);
            var recovering = busyRepository.AcquireAsync(new RuntimeAcquireRequest
            {
                WorldId = 1,
                CharacterId = contended,
                OwnerId = "db03:busy",
                RequestId = Guid.NewGuid().ToString("N")
            }, CancellationToken.None);
            await Task.Delay(FastFailSqliteConnectionFactory.LockTimeout * 1.5);
            await holding.RollbackAsync();
            await holding.DisposeAsync();
            var recovered = await recovering;
            Require(recovered.Result == 0, $"error classification: lock contention was not recovered by a retry: {recovered.Result}.");
        }

        Require(busyLog.Contains(nameof(DatabaseErrorKind.Busy)), "error classification: lock contention classification was not logged.");
    }

    /// <summary>분류 결과가 실제로 로그에 남는지 보려고 메시지를 모아 두는 검증 전용 로거다.</summary>
    private sealed class CapturingLogger<T> : ILogger<T>
    {
        private readonly List<string> _messages = [];

        public bool Contains(string text)
        {
            lock (_messages)
            {
                return _messages.Any(message => message.Contains(text, StringComparison.Ordinal));
            }
        }

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            lock (_messages)
            {
                _messages.Add(formatter(state, exception));
            }
        }
    }

    /// <summary>SQLITE_BUSY를 오래 기다리지 않고 예외로 받으려고 잠금 대기를 줄여 여는 검증 전용 연결 팩터리다.</summary>
    private sealed class FastFailSqliteConnectionFactory(RelationalDatabaseOptions options) : IRelationalConnectionFactory
    {
        public static readonly TimeSpan LockTimeout = TimeSpan.FromSeconds(1);

        public async Task<DbConnection> OpenAsync(string logicalName, CancellationToken cancellationToken = default)
        {
            var builder = new SqliteConnectionStringBuilder(options.GetConnectionString(logicalName))
            {
                DefaultTimeout = (int)LockTimeout.TotalSeconds
            };
            var connection = new SqliteConnection(builder.ToString());
            await connection.OpenAsync(cancellationToken);
            return connection;
        }

        // SQLite에는 읽기 복제본이 없다. 원본과 같은 연결을 돌려준다.
        public Task<DbConnection> OpenReadAsync(string logicalName, CancellationToken cancellationToken = default)
            => OpenAsync(logicalName, cancellationToken);

        public QueryFactory CreateQueryFactory(DbConnection connection) => new(connection, new SqliteCompiler());
    }

    private static IDatabaseDialect CreateDialect(DatabaseProvider provider) => provider switch
    {
        DatabaseProvider.Sqlite => new SqliteDatabaseDialect(),
        DatabaseProvider.MySql => new MySqlDatabaseDialect(),
        DatabaseProvider.PostgreSql => new PostgreSqlDatabaseDialect(),
        _ => throw new InvalidOperationException()
    };

    private static async Task<int> ExecuteAsync(DbConnection connection, string sql, params (string Name, object Value)[] parameters)
        => await ExecuteAsync(connection, sql, null, parameters);

    private static async Task<int> ExecuteAsync(
        DbConnection connection,
        string sql,
        DbTransaction? transaction,
        params (string Name, object Value)[] parameters)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.Transaction = transaction;
        AddParameters(command, parameters);
        return await command.ExecuteNonQueryAsync();
    }

    private static async Task<object?> ScalarAsync(
        DbConnection connection,
        string sql,
        params (string Name, object Value)[] parameters)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        AddParameters(command, parameters);
        return await command.ExecuteScalarAsync();
    }

    private static void AddParameters(DbCommand command, IEnumerable<(string Name, object Value)> parameters)
    {
        foreach (var (name, value) in parameters)
        {
            var parameter = command.CreateParameter();
            parameter.ParameterName = name;
            parameter.Value = value;
            command.Parameters.Add(parameter);
        }
    }

    private static int _passedAssertions;

    private static void Require(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }

        _passedAssertions++;
    }
}
