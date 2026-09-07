using System.Data.Common;
using DBWorkerServer;
using LoginServer.Domain;
using LoginServer.Infrastructure.Database;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using SharedPersistence;
using SharedProtocol;
using StackExchange.Redis;

internal static class DatabaseContractVerification
{
    private static readonly string[] LogicalDatabases = ["Account", "Master", "Game1", "Game2"];

    public static async Task RunAsync(string providerName, string repositoryRoot)
    {
        var provider = ParseProvider(providerName);
        var temporaryDirectory = Path.Combine(Path.GetTempPath(), $"db03-{provider}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(temporaryDirectory);

        try
        {
            var options = CreateOptions(provider, temporaryDirectory);
            await VerifyInvalidConfigurationAsync(provider, temporaryDirectory);
            await InitializeSchemasAsync(options, repositoryRoot);
            await SeedAsync(options);
            await VerifyContractsAsync(options, repositoryRoot);
            Console.WriteLine($"DB03 R01-R12 contract checks passed for {provider}.");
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

        Require(unknownRejected, "R01 unknown provider was accepted.");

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

        Require(missingRejected, "R01 missing connection was accepted.");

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

        Require(outsideRejected, "R01 SQLite path escape was accepted.");
        await Task.CompletedTask;
    }

    private static async Task InitializeSchemasAsync(RelationalDatabaseOptions options, string repositoryRoot)
    {
        var providerFolder = options.GetProvider() switch
        {
            DatabaseProvider.Sqlite => "sqlite",
            DatabaseProvider.MySql => "mysql",
            DatabaseProvider.PostgreSql => "postgresql",
            _ => throw new InvalidOperationException()
        };
        var schemaNames = new Dictionary<string, string>
        {
            ["Account"] = "account.sql",
            ["Master"] = "master.sql",
            ["Game1"] = "game.sql",
            ["Game2"] = "game.sql"
        };
        var factory = new RelationalConnectionFactory(Options.Create(options));

        foreach (var logicalName in LogicalDatabases)
        {
            await using var connection = await factory.OpenAsync(logicalName);
            await using var command = connection.CreateCommand();
            command.CommandText = await File.ReadAllTextAsync(Path.Combine(repositoryRoot, "database", "schema", providerFolder, schemaNames[logicalName]));
            await command.ExecuteNonQueryAsync();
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

    private static async Task VerifyContractsAsync(RelationalDatabaseOptions options, string repositoryRoot)
    {
        var provider = options.GetProvider();
        var dialect = CreateDialect(provider);
        var factory = new RelationalConnectionFactory(Options.Create(options));
        var accountRepository = new AccountRepository(factory, dialect, NullLogger<AccountRepository>.Instance);

        var accountCreates = Enumerable.Range(0, 8)
            .Select(index => accountRepository.CreateAccountAsync($"d{Guid.NewGuid():N}"[..13] + $"-{index}@example.com", "Pass1234!"));
        var accounts = await Task.WhenAll(accountCreates);
        Require(accounts.All(result => result.ErrorCode == ErrorCode.None && result.AccountId > 0),
            $"R03 parallel account insert failed: {string.Join(',', accounts.Select(result => $"{result.ErrorCode}:{result.AccountId}"))}");
        Require(accounts.Select(result => result.AccountId).Distinct().Count() == accounts.Length, "R03 account IDs collided.");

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
        Require(first > 0 && second > 0, "R02/R05 Unicode character create failed.");
        Require((await firstWorld.ListAsync(accountId, CancellationToken.None)).Data?.Characters.Single().CharacterId == first,
            "R11 world 1 list contract failed.");
        Require((await secondWorld.ListAsync(accountId, CancellationToken.None)).Data?.Characters.Single().CharacterId == second,
            "R02 world 2 isolation failed.");

        var caseUpper = await CreateCharacterAsync(firstWorld, 1, accountId + 1, "CaseA");
        var caseLower = await CreateCharacterAsync(firstWorld, 1, accountId + 2, "casea");
        Require(caseUpper > 0 && caseLower > 0, "R05 case-sensitive nickname contract failed.");

        var concurrentRequests = Enumerable.Range(0, 4)
            .Select(index => CreateCharacterAsync(firstWorld, 1, accountId + 10 + index, $"P{index}{Guid.NewGuid():N}"[..8]));
        var concurrentIds = await Task.WhenAll(concurrentRequests);
        Require(concurrentIds.All(id => id > 0) && concurrentIds.Distinct().Count() == concurrentIds.Length,
            $"R03 parallel character IDs collided: {string.Join(',', concurrentIds)}");

        await VerifyRollbackAndConstraintsAsync(factory, dialect);
        await VerifyWriterAndReplayAsync(firstWorld, factory, dialect, first);
        await VerifyNpcContractAsync(options, dialect, factory);

        await using (var accountConnection = await factory.OpenAsync("Account"))
        {
            var marker = $"p{Guid.NewGuid():N}"[..13] + "@example.com";
            await ExecuteAsync(accountConnection,
                $"INSERT INTO {dialect.QuoteIdentifier("Account")} ({dialect.QuoteIdentifier("Email")},{dialect.QuoteIdentifier("SaltValue")},{dialect.QuoteIdentifier("HashedPassword")}) VALUES (@email,@salt,@hash)",
                ("@email", marker), ("@salt", new string('a', 64)), ("@hash", new string('b', 64)));
            await InitializeSchemasAsync(options, repositoryRoot);
            var preserved = await ScalarAsync(accountConnection,
                $"SELECT COUNT(*) FROM {dialect.QuoteIdentifier("Account")} WHERE {dialect.QuoteIdentifier("Email")}=@email", ("@email", marker));
            Require(Convert.ToInt32(preserved) == 1, "R10 schema reapply did not preserve data.");
        }

        using var redis = await ConnectionMultiplexer.ConnectAsync("127.0.0.1:6379,abortConnect=false,connectTimeout=2000");
        var redisKey = $"db03:{provider}:{Guid.NewGuid():N}";
        var redisDatabase = redis.GetDatabase();
        await redisDatabase.StringSetAsync(redisKey, "ok", TimeSpan.FromSeconds(30));
        Require(await redisDatabase.StringGetAsync(redisKey) == "ok", "R12 Redis remained unavailable with relational provider.");
        await redisDatabase.KeyDeleteAsync(redisKey);
    }

    private static CharacterRepository CreateCharacterRepository(
        RelationalDatabaseOptions source,
        IDatabaseDialect dialect,
        string gameLogicalName,
        int worldId)
    {
        var options = new RelationalDatabaseOptions
        {
            Provider = source.Provider,
            DataDirectory = source.DataDirectory,
            Connections = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["Master"] = source.Connections["Master"],
                ["Game"] = source.Connections[gameLogicalName]
            }
        };
        return new CharacterRepository(
            new RelationalConnectionFactory(Options.Create(options)),
            dialect,
            new DbWorkerOptions { WorldId = worldId, InternalKey = "db03", WriterLeaseSeconds = 5 });
    }

    private static async Task<long> CreateCharacterAsync(CharacterRepository repository, int worldId, long accountId, string nickname)
    {
        var defaults = await repository.DefaultsAsync(CancellationToken.None);
        Require(defaults.Result == 0 && defaults.Data is not null, "R11 defaults contract failed.");
        var request = new CharacterCreateRequest
        {
            WorldId = worldId,
            AccountId = accountId,
            RequestId = Guid.NewGuid().ToString("N"),
            Character = new CharacterCreateData
            {
                Nickname = nickname,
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
        var created = await repository.CreateAsync(request, CancellationToken.None);
        return created.Result == 0 ? created.Data : 0;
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
            Require(Convert.ToInt32(count) == 0, "R04 transaction rollback failed.");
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

        Require(foreignKeyRejected, "R04 foreign key violation was accepted.");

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

        Require(invalidFlagRejected, "R05 invalid flag was accepted.");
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
        Require(competition.Count(result => result.Result == 0) == 1, "R06 writer competition did not select one owner.");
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
            $"R07 concurrent save replay changed the result: {string.Join(',', concurrentReplay.Select(result => $"{result.Result}:{result.Data?.StateVersion}"))}");
        var saved = concurrentReplay[0];
        var replayed = await repository.SaveAsync(save, CancellationToken.None);
        Require(replayed.Result == 0 && saved.Data?.StateVersion == replayed.Data?.StateVersion,
            "R07 committed save replay changed the result.");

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
        Require(conflict.Result == (int)CharacterServiceResult.RequestConflict, "R07 request payload conflict was not rejected.");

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
        Require(replacement.Result == 0 && replacement.Data!.OwnerEpoch > acquired.OwnerEpoch, "R08 expired writer was not replaced.");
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
        Require(staleSave.Result == (int)CharacterServiceResult.VersionConflict, "R06 stale writer save was accepted.");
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
        Require(ownerAfterStaleRelease == "db03:replacement", "R06 stale release changed the current owner.");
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
            new DbWorkerOptions { WorldId = 1, InternalKey = "db03", WriterLeaseSeconds = 5 });
        var owner = await repository.AcquireAsync(new NpcLeaseRequest
        {
            WorldId = 1,
            OwnerId = "npc:db03",
            RequestId = Guid.NewGuid().ToString("N")
        }, CancellationToken.None);
        var competitor = await repository.AcquireAsync(new NpcLeaseRequest
        {
            WorldId = 1,
            OwnerId = "npc:competitor",
            RequestId = Guid.NewGuid().ToString("N")
        }, CancellationToken.None);
        Require(owner.Result == 0 && competitor.Result == (int)CharacterServiceResult.Busy, "R06 NPC owner competition failed.");

        var failedBatch = await repository.SaveAsync(new NpcSaveRequest
        {
            WorldId = 1,
            OwnerId = "npc:db03",
            OwnerEpoch = owner.Data!.OwnerEpoch,
            RequestId = Guid.NewGuid().ToString("N"),
            Npcs =
            [
                new NpcStateData { NpcId = 101, PositionX = 400, PositionY = 640, PatrolTarget = 1, ExpectedVersion = 0 },
                new NpcStateData { NpcId = 999999, PositionX = 1, PositionY = 1, PatrolTarget = 0, ExpectedVersion = 0 }
            ]
        }, CancellationToken.None);
        Require(failedBatch.Result == (int)CharacterServiceResult.NotFound, "R04 NPC batch failure was not reported.");
        var q = dialect.QuoteIdentifier;
        await using var connection = await factory.OpenAsync("Game1");
        var count = await ScalarAsync(connection,
            $"SELECT COUNT(*) FROM {q("NpcState")} WHERE {q("NpcId")}=101 AND {q("PositionX")}=400");
        Require(Convert.ToInt32(count) == 0, "R04 NPC batch failure did not roll back.");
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

    private static void Require(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }
}
