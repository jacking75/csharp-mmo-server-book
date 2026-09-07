using Microsoft.Extensions.Options;
using Microsoft.Extensions.Logging;
using MemoryPack;
using LoginServer.Application;
using LoginServer.Domain;
using LoginServer.Infrastructure.Database;
using LoginServer.Infrastructure.MasterData;
using SharedProtocol;
using SharedPersistence;
using System.Diagnostics;
using FieldServer;

var databasePath = Path.Combine(Path.GetTempPath(), $"shared-persistence-{Guid.NewGuid():N}.db");

try
{
    VerifySharedProtocol();
    VerifyAdmissionRegistry();

    var invalidProviderRejected = false;
    try
    {
        _ = new RelationalConnectionFactory(Options.Create(new RelationalDatabaseOptions { Provider = "Unknown" }));
    }
    catch (InvalidOperationException)
    {
        invalidProviderRejected = true;
    }

    if (!invalidProviderRejected)
    {
        throw new InvalidOperationException("미등록 Provider가 거절되지 않았다.");
    }

    await File.WriteAllBytesAsync(databasePath, []);
    var options = new RelationalDatabaseOptions
    {
        Provider = "Sqlite",
        DataDirectory = Path.GetDirectoryName(databasePath),
        Connections = new Dictionary<string, string>
        {
            ["Probe"] = $"Data Source={Path.GetFileName(databasePath)};Mode=ReadWrite;Foreign Keys=True;Pooling=False"
        }
    };
    var factory = new RelationalConnectionFactory(Options.Create(options));

    await using (var connection = await factory.OpenAsync("Probe"))
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "CREATE TABLE Probe (Id INTEGER PRIMARY KEY, Value TEXT NOT NULL);";
        await command.ExecuteNonQueryAsync();
        command.CommandText = "INSERT INTO Probe (Value) VALUES ('ok');";
        await command.ExecuteNonQueryAsync();
        command.CommandText = "SELECT COUNT(*) FROM Probe;";
        var count = Convert.ToInt32(await command.ExecuteScalarAsync());
        if (count != 1)
        {
            throw new InvalidOperationException("Sqlite 기본 CRUD 검증에 실패했다.");
        }

        var schemaDirectory = Path.Combine(Environment.CurrentDirectory, "database", "schema", "sqlite");
        foreach (var schemaName in new[] { "account.sql", "master.sql", "game.sql" })
        {
            command.CommandText = await File.ReadAllTextAsync(Path.Combine(schemaDirectory, schemaName));
            await command.ExecuteNonQueryAsync();
        }

        command.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = 'Character';";
        if (Convert.ToInt32(await command.ExecuteScalarAsync()) != 1)
        {
            throw new InvalidOperationException("Game SQLite 스키마 검증에 실패했다.");
        }
    }

    var developmentDirectory = Path.Combine(Path.GetTempPath(), $"database-setup-{Guid.NewGuid():N}");
    try
    {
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
        await VerifyCharacterRepositoryAsync(developmentFactory);
        await using (var masterConnection = await developmentFactory.OpenAsync("Master"))
        {
            await using var command = masterConnection.CreateCommand();
            command.CommandText = "SELECT COUNT(*) FROM World;";
            if (Convert.ToInt32(await command.ExecuteScalarAsync()) != 2)
            {
                throw new InvalidOperationException("개발 월드 fixture 검증에 실패했다.");
            }

            command.CommandText = "SELECT COUNT(*) FROM CharacterBasicLook;";
            if (Convert.ToInt32(await command.ExecuteScalarAsync()) != 7)
            {
                throw new InvalidOperationException("개발 기본 외형 fixture 검증에 실패했다.");
            }
        }

        await using (var gameConnection = await developmentFactory.OpenAsync("GameWorld1"))
        {
            await using var command = gameConnection.CreateCommand();
            command.CommandText = "SELECT COUNT(*) FROM NpcSpawn;";
            if (Convert.ToInt32(await command.ExecuteScalarAsync()) != 2)
            {
                throw new InvalidOperationException("개발 NPC fixture 검증에 실패했다.");
            }

            command.CommandText = "INSERT INTO Character (AccountId, Nickname, Exp, Level, Hp, Mp, LocationX, LocationY, Gold, ChannelNum, IsStatus, IsDelete) VALUES (99, 'KeepMe', 0, 1, 100, 50, 128, 128, 0, 1, 0, 0);";
            await command.ExecuteNonQueryAsync();
        }

        await RunDatabaseSetupAsync(developmentDirectory);
        await using (var gameConnection = await developmentFactory.OpenAsync("GameWorld1"))
        {
            await using var command = gameConnection.CreateCommand();
            command.CommandText = "SELECT COUNT(*) FROM Character WHERE Nickname = 'KeepMe';";
            if (Convert.ToInt32(await command.ExecuteScalarAsync()) != 1)
            {
                throw new InvalidOperationException("SQLite 초기화 재실행이 사용자 캐릭터를 보존하지 못했다.");
            }
        }
    }
    finally
    {
        if (Directory.Exists(developmentDirectory))
        {
            Directory.Delete(developmentDirectory, true);
        }
    }

    Console.WriteLine("SharedPersistence SQLite probe passed.");
}
finally
{
    if (File.Exists(databasePath))
    {
        File.Delete(databasePath);
    }
}

static void VerifySharedProtocol()
{
    var request = new LoginRequest
    {
        AccountId = 101,
        EnterFieldToken = "token",
    };
    var data = MemoryPackSerializer.Serialize(request);
    PacketHeader.Write(data, PacketId.LoginRequest);

    if (PacketHeader.ReadId(data) != (ushort)PacketId.LoginRequest)
    {
        throw new InvalidOperationException("공개 패킷 ID 헤더 검증에 실패했다.");
    }

    var restoredRequest = MemoryPackSerializer.Deserialize<LoginRequest>(data);
    if (restoredRequest is null
        || restoredRequest.AccountId != request.AccountId
        || restoredRequest.EnterFieldToken != request.EnterFieldToken)
    {
        throw new InvalidOperationException("로그인 요청 직렬화 계약 검증에 실패했다.");
    }

    var fieldResponse = new FieldEnterResponse
    {
        Result = 0,
        CharacterId = 202,
        WorldId = 1,
        ChannelId = 2,
        MapId = 3,
        SpawnX = 12.5f,
        SpawnY = 24.5f,
    };
    var responseData = MemoryPackSerializer.Serialize(fieldResponse);
    PacketHeader.Write(responseData, PacketId.FieldEnterResponse);
    var restoredResponse = MemoryPackSerializer.Deserialize<FieldEnterResponse>(responseData);
    if (restoredResponse is null
        || restoredResponse.CharacterId != fieldResponse.CharacterId
        || restoredResponse.WorldId != fieldResponse.WorldId
        || restoredResponse.ChannelId != fieldResponse.ChannelId
        || restoredResponse.MapId != fieldResponse.MapId
        || restoredResponse.SpawnX != fieldResponse.SpawnX
        || restoredResponse.SpawnY != fieldResponse.SpawnY)
    {
        throw new InvalidOperationException("필드 입장 응답 직렬화 계약 검증에 실패했다.");
    }

    var oversizedPacketRejected = false;
    try
    {
        PacketHeader.Write(new byte[PacketHeader.MaxFrameSize + 1], PacketId.LoginRequest);
    }
    catch (ArgumentOutOfRangeException)
    {
        oversizedPacketRejected = true;
    }

    if (!oversizedPacketRejected)
    {
        throw new InvalidOperationException("최대 프레임 크기 검증에 실패했다.");
    }
}

static void VerifyAdmissionRegistry()
{
    var options = new FieldOptions
    {
        WorldId = 1, ChannelId = 1, MapId = 1, SpawnX = 1312, SpawnY = 896,
        MaxCharacters = 1, LeaseSeconds = 15, CleanupIntervalSeconds = 1,
    };
    var registry = new AdmissionRegistry(options, TimeProvider.System);
    var first = new FieldJoinRequest
    {
        GatewayInstanceId = Guid.NewGuid().ToString("N"), AdmissionId = Guid.NewGuid().ToString("N"),
        AccountId = 1, CharacterId = 10, NickName = "First", WorldId = 1, ChannelId = 1,
    };
    if (registry.Join(first).Result != 0 || registry.Join(first).Result != 0 || registry.Count != 1)
        throw new InvalidOperationException("Field admission idempotency verification failed.");
    var duplicate = new FieldJoinRequest
    {
        GatewayInstanceId = first.GatewayInstanceId, AdmissionId = Guid.NewGuid().ToString("N"),
        AccountId = 1, CharacterId = 11, NickName = "Second", WorldId = 1, ChannelId = 1,
    };
    if (registry.Join(duplicate).Result != (int)FieldAdmissionResult.AlreadyAdmitted)
        throw new InvalidOperationException("Field duplicate admission verification failed.");
    var renew = registry.Renew(first.GatewayInstanceId, [first.AdmissionId, duplicate.AdmissionId]);
    if (renew.RenewedAdmissionIds.Count != 1 || renew.MissingAdmissionIds.Count != 1)
        throw new InvalidOperationException("Field renewal verification failed.");
    registry.Leave(first.GatewayInstanceId, first.AdmissionId);
    registry.Leave(first.GatewayInstanceId, first.AdmissionId);
    if (registry.Count != 0) throw new InvalidOperationException("Field leave idempotency verification failed.");
}

static async Task VerifyCharacterRepositoryAsync(IRelationalConnectionFactory connections)
{
    using var loggerFactory = LoggerFactory.Create(_ => { });
    var master = new MasterDataProvider(connections, loggerFactory.CreateLogger<MasterDataProvider>());
    master.Init();
    var repository = new GameRepository(connections, master, new SqliteDatabaseDialect(),
        loggerFactory.CreateLogger<GameRepository>());
    var info = new CreateCharacterInfo
    {
        Nickname = "TxnCheck",
        Eye = 0,
        Armor = 1001,
        Helmet = 1002,
        HairStyle = 1003,
        Cloak = 1004,
        Dress = 1005,
        Pants = 1006,
        Mustache = 1007,
    };

    var (errorCode, characterId) = await repository.CreateCharacterWithDefaults(99, 1, info);
    if (errorCode != ErrorCode.None || characterId <= 0)
    {
        throw new InvalidOperationException("Character create transaction verification failed.");
    }

    await using (var connection = await connections.OpenAsync("GameWorld1"))
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM CharacterItem WHERE CharacterId = $id;";
        var parameter = command.CreateParameter();
        parameter.ParameterName = "$id";
        parameter.Value = characterId;
        command.Parameters.Add(parameter);
        var itemCount = Convert.ToInt32(await command.ExecuteScalarAsync());
        if (itemCount != 7)
        {
            throw new InvalidOperationException("Character item transaction verification failed.");
        }

        command.CommandText = "SELECT COUNT(*) FROM CharacterLook WHERE CharacterId = $id;";
        if (Convert.ToInt32(await command.ExecuteScalarAsync()) != 1)
        {
            throw new InvalidOperationException("Character look transaction verification failed.");
        }
    }

    if (await repository.ValidCharacterId(100, info.Nickname, 1) != ErrorCode.AccountIdMismatch
        || await repository.MarkCharacterDeleted(99, info.Nickname, 1, ItemStatus.ItemDelete) != ErrorCode.None)
    {
        throw new InvalidOperationException("Character ownership or delete transaction verification failed.");
    }

    await using (var connection = await connections.OpenAsync("GameWorld1"))
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT IsDelete FROM Character WHERE CharacterId = $id;";
        var parameter = command.CreateParameter();
        parameter.ParameterName = "$id";
        parameter.Value = characterId;
        command.Parameters.Add(parameter);
        if (Convert.ToInt32(await command.ExecuteScalarAsync()) != 1)
        {
            throw new InvalidOperationException("Character delete flag verification failed.");
        }

        command.CommandText = "SELECT COUNT(*) FROM CharacterItem WHERE CharacterId = $id AND Status = 1;";
        if (Convert.ToInt32(await command.ExecuteScalarAsync()) != 7)
        {
            throw new InvalidOperationException("Character item delete flag verification failed.");
        }
    }
}

static async Task RunDatabaseSetupAsync(string dataDirectory)
{
    var root = Environment.CurrentDirectory;
    var toolPath = Path.Combine(root, "tools", "DatabaseSetup", "bin", "Debug", "net10.0", "DatabaseSetup.dll");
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
