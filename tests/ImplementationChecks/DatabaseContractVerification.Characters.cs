using DBWorkerServer;
using LoginServer.Domain;
using LoginServer.Infrastructure.Database;
using Microsoft.Extensions.Options;
using SharedPersistence;
using SharedProtocol;

// 계정·캐릭터: 동시 생성, 월드 격리, 체형·클래스, 닉네임 규칙, 머리 모양.
internal static partial class DatabaseContractVerification
{
    /// <summary>계정 여덟 개를 동시에 만들어 모두 성공하고 번호가 겹치지 않는지 본다. 첫 계정 번호를 돌려준다.</summary>
    private static async Task<long> VerifyParallelAccountCreationAsync(AccountRepository accountRepository)
    {
        var accountCreates = Enumerable.Range(0, 8)
            .Select(index => accountRepository.CreateAccountAsync($"d{Guid.NewGuid():N}"[..13] + $"-{index}@example.com", "Pass1234!"));
        var accounts = await Task.WhenAll(accountCreates);
        Require(accounts.All(result => result.ErrorCode == ErrorCode.None && result.AccountId > 0),
            $"concurrency: parallel account insert failed: "
            + $"{string.Join(',', accounts.Select(result => $"{result.ErrorCode}:{result.AccountId}"))}");
        Require(accounts.Select(result => result.AccountId).Distinct().Count() == accounts.Length, "concurrency: account IDs collided.");
        return accounts[0].AccountId;
    }

    /// <summary>같은 계정·같은 닉네임이 두 월드에 각각 생기고, 서로의 목록에 섞이지 않는지 본다. 월드 1 캐릭터 번호를 돌려준다.</summary>
    private static async Task<long> VerifyWorldIsolationAsync(CharacterRepository firstWorld, CharacterRepository secondWorld,
        long accountId)
    {
        var first = await CreateCharacterAsync(firstWorld, 1, accountId, "한글A");
        var second = await CreateCharacterAsync(secondWorld, 2, accountId, "한글A");
        Require(first > 0 && second > 0, "unicode nickname: character create failed.");
        Require((await firstWorld.ListAsync(accountId, CancellationToken.None)).Data?.Characters.Single().CharacterId == first,
            "seed data: world 1 list contract failed.");
        Require((await secondWorld.ListAsync(accountId, CancellationToken.None)).Data?.Characters.Single().CharacterId == second,
            "world isolation: world 2 isolation failed.");
        return first;
    }

    private static async Task VerifyCharacterIdentityAsync(CharacterRepository firstWorld, long accountId)
    {
        var typed = await CreateCharacterAsync(firstWorld, 1, accountId + 100, "Typed",
            (byte)CharacterBodyType.Female, (byte)CharacterClassCode.Archer);
        var typedList = await firstWorld.ListAsync(accountId + 100, CancellationToken.None);
        Require(typed > 0
            && typedList.Data?.Characters.Single() is
                { BodyType: (byte)CharacterBodyType.Female, ClassCode: (byte)CharacterClassCode.Archer },
            "seed data: character body/class contract failed.");

        var typedEquipment = await firstWorld.LoadEquipmentAsync(
            new EquipmentLoadRequest { WorldId = 1, CharacterId = typed }, CancellationToken.None);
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
    }

    private static async Task VerifyNicknameContractsAsync(CharacterRepository firstWorld, long accountId)
    {
        var caseUpper = await CreateCharacterAsync(firstWorld, 1, accountId + 1, "CaseA");
        var caseLower = await CreateCharacterAsync(firstWorld, 1, accountId + 2, "casea");
        Require(caseUpper > 0 && caseLower > 0, "constraint: case-sensitive nickname contract failed.");

        var concurrentRequests = Enumerable.Range(0, 4)
            .Select(index => CreateCharacterAsync(firstWorld, 1, accountId + 10 + index, $"P{index}{Guid.NewGuid():N}"[..8]));
        var concurrentIds = await Task.WhenAll(concurrentRequests);
        Require(concurrentIds.All(id => id > 0) && concurrentIds.Distinct().Count() == concurrentIds.Length,
            $"concurrency: parallel character IDs collided: {string.Join(',', concurrentIds)}");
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
            var equipment = await repository.LoadEquipmentAsync(
                new EquipmentLoadRequest { WorldId = 1, CharacterId = created.Data }, CancellationToken.None);
            Require(equipment.Result == 0 && equipment.Data!.Appearance.HairStyle == hair.ImageNumber,
                "Hair appearance did not resolve the saved code.");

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
}
