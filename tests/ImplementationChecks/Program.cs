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
using FieldServer.World;
using SharedWorld;

var databasePath = Path.Combine(Path.GetTempPath(), $"shared-persistence-{Guid.NewGuid():N}.db");

try
{
    VerifySharedProtocol();
    VerifyFieldRuntimeContracts();
    VerifyAdmissionRegistry();
    VerifyAuthoritativeMovement();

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

static void VerifyFieldRuntimeContracts()
{
    var leave = MemoryPackSerializer.Serialize(new LeaveFieldRequest());
    PacketHeader.Write(leave, PacketId.LeaveFieldRequest);
    if (PacketHeader.ReadId(leave) != (ushort)PacketId.LeaveFieldRequest)
        throw new InvalidOperationException("정상 퇴장 패킷 계약 검증에 실패했다.");

    var ping = MemoryPackSerializer.Serialize(new LinkPing { Sequence = 9 });
    PacketHeader.Write(ping, PacketId.MoveInput);
    PacketHeader.WriteId(ping, (ushort)InternalFieldPacketId.LinkPing);
    var restoredPing = MemoryPackSerializer.Deserialize<LinkPing>(ping);
    if (PacketHeader.ReadId(ping) != (ushort)InternalFieldPacketId.LinkPing || restoredPing?.Sequence != 9)
        throw new InvalidOperationException("내부 링크 ping 계약 검증에 실패했다.");

    var admission = new FieldJoinRequest { GatewayInstanceId = Guid.NewGuid().ToString("N"), AdmissionId = Guid.NewGuid().ToString("N"), SessionId = "rate", AccountId = 1, CharacterId = 1, NickName = "Rate", WorldId = 1, ChannelId = 1, MapId = 1, RouteEpoch = 1 };
    var player = new PlayerState(admission, new RuntimeData { MapId = 1, PositionX = 1312, PositionY = 896 });
    for (uint sequence = 1; sequence <= 30; sequence++)
        if (!player.SetInput(new MoveInput { Sequence = sequence, DirectionX = 1 }, sequence)) throw new InvalidOperationException("입력 제한 이전 입력이 거절됐다.");
    if (player.SetInput(new MoveInput { Sequence = 31, DirectionX = 1 }, 31))
        throw new InvalidOperationException("초당 입력 제한 검증에 실패했다.");
}

static void VerifyAuthoritativeMovement()
{
    if (!MapCatalog.IsWalkable(1, 1312, 896) || MapCatalog.IsWalkable(1, 0, 0))
        throw new InvalidOperationException("Shared map collision verification failed.");
    if (!MapCatalog.TryGetPortal(1, 2180, 1284, out var portal) || portal.TargetMapId != 2 || !MapCatalog.IsWalkable(portal.TargetMapId, portal.TargetX, portal.TargetY))
        throw new InvalidOperationException("Field portal route verification failed.");
    var world = new FieldWorld();
    var admission = new FieldJoinRequest { GatewayInstanceId = Guid.NewGuid().ToString("N"), AdmissionId = Guid.NewGuid().ToString("N"), SessionId = "test", AccountId = 10, CharacterId = 20, NickName = "Mover", WorldId = 1, ChannelId = 1, MapId = 1 };
    if (!world.TryAdd(admission, new RuntimeData { MapId = 1, PositionX = 1312, PositionY = 896 }))
        throw new InvalidOperationException("Field player add verification failed.");
    world.ApplyMove(admission.AdmissionId, new MoveInput { Sequence = 1, DirectionX = 1, DirectionY = 1 }, 1000);
    world.Tick(1001);
    if (!world.TryGet(admission.AdmissionId, out var player) || player.X <= 1312 || player.Y <= 896)
        throw new InvalidOperationException("Authoritative diagonal movement verification failed.");
    world.ApplyMove(admission.AdmissionId, new MoveInput { Sequence = 1, DirectionX = -1, DirectionY = 0 }, 1002);
    world.Tick(1003);
    if (player.LastInputSequence != 1) throw new InvalidOperationException("Out-of-order input verification failed.");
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
