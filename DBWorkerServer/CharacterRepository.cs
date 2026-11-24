using Microsoft.Extensions.Logging.Abstractions;
using SharedPersistence;
using SharedProtocol;
using SqlKata.Execution;

namespace DBWorkerServer;

public sealed partial class CharacterRepository(IRelationalConnectionFactory connections, IDatabaseDialect dialect, DbWorkerOptions options,
    ILogger<CharacterRepository>? logger = null, DbWorkerMetrics? metrics = null)
{
    private const string RepositoryName = "character";

    private readonly ILogger _logger = logger ?? NullLogger<CharacterRepository>.Instance;
    private readonly DbWorkerMetrics _metrics = metrics ?? new DbWorkerMetrics();

    private static readonly string[] SqlIdentifiers =
    [
        "CharacterRuntime", "CharacterEquipment", "OperationReceipt", "CharacterBasicLook", "CharacterItem", "CharacterLook",
        "CharacterInfo", "Character", "LeaseExpiresAtUnixMs", "CompletedAtUnixMs", "HashedPassword",
        "CharacterItemId", "CharacterId", "ExpectedVersion", "StateVersion", "OwnerEpoch", "OwnerId",
        "PayloadHash", "ResponseJson", "RequestId", "Operation", "AccountId", "Nickname", "ChannelNum",
        "IsStatus", "IsDelete", "PositionX", "PositionY", "MapId", "HairStyle", "Mustache", "Dress",
        "Pants", "Cloak", "Helmet", "Armor", "Exp", "Level", "Hp", "Mp", "LocationX", "LocationY",
        "Gold", "Code", "Type", "Status", "Eye", "BodyType", "ClassCode", "Slot", "Version",
        "Name", "LimitLevel", "ImageNumber", "Rarity", "EnhanceLevel", "Defence", "Attack",
        "Quantity", "MaxStack", "DeadAtUnixMs", "CharacterSkill", "SkillId", "SkillLevel",
        "LearnedAtUnixMs", "RequiredLevel", "Enabled", "Skill"
    ];

    public async Task<CharacterServiceResponse<CharacterListData>> ListAsync(long accountId, CancellationToken token)
    {
        try
        {
            await using var connection = await connections.OpenAsync("Game", token);
            using var db = connections.CreateQueryFactory(connection);

            var characters = (await db.Query("Character")
                .Where("AccountId", accountId)
                .Where("IsDelete", 0)
                .Where("IsStatus", 0)
                .Select("CharacterId", "AccountId", "Level", "Nickname", "BodyType", "ClassCode")
                .GetAsync<CharacterSummary>()).ToList();

            var looks = characters.Count == 0 ? [] : (await db.Query("CharacterLook")
                .WhereIn("CharacterId", characters.Select(x => x.CharacterId))
                .Where("IsDelete", 0)
                .Select("CharacterId", "Eye", "HairStyle", "Mustache", "Cloak", "Pants", "Dress", "Armor", "Helmet")
                .GetAsync<CharacterAppearance>()).ToList();

            return Ok(new CharacterListData { Characters = characters, Looks = looks });
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            return FailFromDatabase<CharacterListData>(exception, nameof(ListAsync), 13);
        }
    }

    public async Task<CharacterServiceResponse<CharacterDefaultsData>> DefaultsAsync(CancellationToken token)
    {
        try
        {
            await using var connection = await connections.OpenReadAsync("Master", token);
            using var db = connections.CreateQueryFactory(connection);

            var looks = (await db.Query("CharacterBasicLook").Select("Code", "Type").GetAsync<BasicLook>()).ToArray();
            var codes = looks.GroupBy(x => x.Type).ToDictionary(group => group.Key, group => group.Min(x => x.Code));
            var hairStyles = (await db.Query("Item")
                .WhereIn("Code", looks.Where(x => x.Type == 3).Select(x => x.Code))
                .Where("Type", "BasicLook")
                .Select("Code", "Name", "ImageNumber")
                .OrderBy("Code")
                .GetAsync<HairStyleOption>()).ToArray();

            if (hairStyles.Any(x => x.ImageNumber is < 0 or > 4))
            {
                throw new InvalidDataException("지원하지 않는 머리 어셋 번호다.");
            }

            if (!Enumerable.Range(1, 7).All(codes.ContainsKey))
            {
                return Fail<CharacterDefaultsData>(CharacterServiceResult.NotFound, 26);
            }

            return Ok(new CharacterDefaultsData
            {
                HairStyles = hairStyles,
                BodyType = (byte)CharacterBodyType.Male,
                ClassCode = (byte)CharacterClassCode.Warrior,
                Eye = 0,
                Armor = codes[1],
                Helmet = codes[2],
                HairStyle = codes[3],
                Cloak = codes[4],
                Dress = codes[5],
                Pants = codes[6],
                Mustache = codes[7],
            });
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            return FailFromDatabase<CharacterDefaultsData>(exception, nameof(DefaultsAsync), 26);
        }
    }

    public Task<CharacterServiceResponse<object>> DeleteAsync(CharacterDeleteRequest request, CancellationToken token)
        => RetryDatabaseFailureAsync(() => DeleteAttemptAsync(request, token), token);

    private async Task<CharacterServiceResponse<object>> DeleteAttemptAsync(CharacterDeleteRequest request, CancellationToken token)
    {
        if (!ValidRequestId(request.RequestId) || request.AccountId <= 0 || request.CharacterId <= 0
            || string.IsNullOrWhiteSpace(request.NickName))
        {
            return Fail<object>(CharacterServiceResult.InvalidRequest, 16);
        }

        try
        {
            using var writeLease = await DatabaseWriteGate.EnterAsync(dialect.Provider, token);
            await using var connection = await connections.OpenAsync("Game", token);
            await using var transaction = await dialect.BeginWriteTransactionAsync(connection, token);

            var hash = Hash(request);
            var prior = await ReceiptAsync<object>(connection, transaction, request.RequestId, "delete", hash, token);
            if (prior is not null)
            {
                return prior;
            }

            if (!await ReserveReceiptAsync(connection, transaction, request.RequestId, "delete", hash, token))
            {
                await transaction.RollbackAsync(token);
                return Fail<object>(CharacterServiceResult.DatabaseFailure, 16, request.RequestId);
            }

            var rows = await ExecuteAsync(connection, transaction,
                "UPDATE Character SET IsDelete=1 WHERE CharacterId=@id AND AccountId=@account AND Nickname=@name AND IsDelete=0"
                + " AND NOT EXISTS (SELECT 1 FROM CharacterRuntime WHERE CharacterId=@id AND OwnerId IS NOT NULL)",
                token, ("@id", request.CharacterId), ("@account", request.AccountId), ("@name", request.NickName));
            if (rows != 1)
            {
                await transaction.RollbackAsync(token);
                return Fail<object>(CharacterServiceResult.OwnershipMismatch, 16, request.RequestId);
            }

            await ExecuteAsync(connection, transaction, "UPDATE CharacterLook SET IsDelete=1 WHERE CharacterId=@id", token,
                ("@id", request.CharacterId));
            await ExecuteAsync(connection, transaction, "UPDATE CharacterItem SET Status=1 WHERE CharacterId=@id", token,
                ("@id", request.CharacterId));

            var response = Ok<object>(new(), request.RequestId);
            await CompleteReceiptAsync(connection, transaction, request.RequestId, response, token);
            await transaction.CommitAsync(token);
            return response;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            return FailFromDatabase<object>(exception, nameof(DeleteAsync), 16, request.RequestId);
        }
    }

    public async Task<CharacterServiceResponse<CharacterEntryData>> EntryAsync(CharacterEntryRequest request, CancellationToken token)
    {
        try
        {
            await using var connection = await connections.OpenAsync("Game", token);
            using var db = connections.CreateQueryFactory(connection);

            var entry = await db.Query("Character")
                .Join("CharacterRuntime", "Character.CharacterId", "CharacterRuntime.CharacterId")
                .Where("Character.AccountId", request.AccountId)
                .Where("Character.Nickname", request.NickName)
                .Where("Character.IsDelete", 0)
                .Select("Character.AccountId", "Character.CharacterId", "Character.ChannelNum", "CharacterRuntime.MapId")
                .FirstOrDefaultAsync<CharacterEntryData>();

            return entry is null ? Fail<CharacterEntryData>(CharacterServiceResult.NotFound, 11) : Ok(entry);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            return FailFromDatabase<CharacterEntryData>(exception, nameof(EntryAsync), 13);
        }
    }

    private sealed class BasicLook
    {
        public int Code { get; set; }
        public int Type { get; set; }
    }
}
