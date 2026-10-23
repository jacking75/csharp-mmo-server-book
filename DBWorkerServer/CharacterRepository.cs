using System.Data.Common;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using SharedObservability;
using SharedPersistence;
using SharedProtocol;
using SqlKata.Execution;

namespace DBWorkerServer;

public sealed class CharacterRepository(IRelationalConnectionFactory connections, IDatabaseDialect dialect, DbWorkerOptions options, ILogger<CharacterRepository>? logger = null, DbWorkerMetrics? metrics = null)
{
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
            var characters = (await db.Query("Character").Where("AccountId", accountId).Where("IsDelete", 0)
                .Where("IsStatus", 0).Select("CharacterId", "AccountId", "Level", "Nickname", "BodyType", "ClassCode").GetAsync<CharacterSummary>()).ToList();
            var looks = characters.Count == 0 ? [] : (await db.Query("CharacterLook").WhereIn("CharacterId", characters.Select(x => x.CharacterId))
                .Where("IsDelete", 0).Select("CharacterId", "Eye", "HairStyle", "Mustache", "Cloak", "Pants", "Dress", "Armor", "Helmet").GetAsync<CharacterAppearance>()).ToList();
            return Ok(new CharacterListData { Characters = characters, Looks = looks });
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception exception) { return FailFromDatabase<CharacterListData>(exception, nameof(ListAsync), 13); }
    }

    public async Task<CharacterServiceResponse<CharacterDefaultsData>> DefaultsAsync(CancellationToken token)
    {
        try
        {
            await using var connection = await connections.OpenReadAsync("Master", token);
            using var db = connections.CreateQueryFactory(connection);
            var looks = (await db.Query("CharacterBasicLook").Select("Code", "Type").GetAsync<BasicLook>()).ToArray();
            var codes = looks.GroupBy(x => x.Type).ToDictionary(group => group.Key, group => group.Min(x => x.Code));
            var hairStyles = (await db.Query("Item").WhereIn("Code", looks.Where(x => x.Type == 3).Select(x => x.Code))
                .Where("Type", "BasicLook").Select("Code", "Name", "ImageNumber").OrderBy("Code").GetAsync<HairStyleOption>()).ToArray();
            if (hairStyles.Any(x => x.ImageNumber is < 0 or > 4)) throw new InvalidDataException("지원하지 않는 머리 어셋 번호다.");
            if (!Enumerable.Range(1, 7).All(codes.ContainsKey)) return Fail<CharacterDefaultsData>(CharacterServiceResult.NotFound, 26);
            return Ok(new CharacterDefaultsData { HairStyles = hairStyles, BodyType = (byte)CharacterBodyType.Male, ClassCode = (byte)CharacterClassCode.Warrior, Eye = 0, Armor = codes[1], Helmet = codes[2], HairStyle = codes[3], Cloak = codes[4], Dress = codes[5], Pants = codes[6], Mustache = codes[7] });
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception exception) { return FailFromDatabase<CharacterDefaultsData>(exception, nameof(DefaultsAsync), 26); }
    }

    public Task<CharacterServiceResponse<long>> CreateAsync(CharacterCreateRequest request, CancellationToken token)
        => RetryDatabaseFailureAsync(() => CreateAttemptAsync(request, token), token);

    private async Task<CharacterServiceResponse<long>> CreateAttemptAsync(CharacterCreateRequest request, CancellationToken token)
    {
        if (!ValidRequestId(request.RequestId) || request.AccountId <= 0 || string.IsNullOrWhiteSpace(request.Character.Nickname)
            || request.Character.Nickname.Trim().Length > 8 || !Enum.IsDefined((CharacterBodyType)request.Character.BodyType)
            || !Enum.IsDefined((CharacterClassCode)request.Character.ClassCode))
            return Fail<long>(CharacterServiceResult.InvalidRequest, 14);
        try
        {
            using var writeLease = await DatabaseWriteGate.EnterAsync(dialect.Provider, token);
            var defaults = await DefaultsAsync(token);
            if (defaults.Result != 0 || !SameLook(defaults.Data!, request.Character)) return Fail<long>(CharacterServiceResult.InvalidRequest, 14);
            var catalog = await EquipmentCatalogAsync(token);
            if (!CompleteCatalog(catalog)) return Fail<long>(CharacterServiceResult.NotFound, 26);
            await using var connection = await connections.OpenAsync("Game", token);
            await using var transaction = await dialect.BeginWriteTransactionAsync(connection, token);
            var payloadHash = Hash(request);
            var existing = await ReceiptAsync<long>(connection, transaction, request.RequestId, "create", payloadHash, token);
            if (existing is not null) return existing;
            if (!await ReserveReceiptAsync(connection, transaction, request.RequestId, "create", payloadHash, token))
            { await transaction.RollbackAsync(token); return Fail<long>(CharacterServiceResult.DatabaseFailure, 14, request.RequestId); }
            var basic = await BasicAsync(token);
            var id = await InsertCharacterAsync(connection, transaction, request.AccountId, request.Character, basic, token);
            var fields = request.Character;
            // 캐릭터 하나를 만드는 데 왕복이 50회를 넘던 자리다. 아이템 28줄을 한 줄씩 넣고
            // 그때마다 생성된 키를 따로 물었기 때문이다. 지금은 여러 줄 INSERT 한 번 + 키 조회 한 번이다.
            var appearanceCodes = new[] { fields.Dress, fields.Pants, fields.HairStyle, fields.Mustache, fields.Cloak, fields.Helmet, fields.Armor };
            var equippable = Equippable(catalog).Where(item => item.ImageNumber is >= 1 and <= 3).OrderBy(item => item.Slot).ThenBy(item => item.ImageNumber).ToList();
            await InsertCharacterItemsAsync(connection, transaction, id, [.. appearanceCodes, .. equippable.Select(item => item.Code)], token);
            var itemIdByCode = await CharacterItemIdsByCodeAsync(connection, transaction, id, [.. equippable.Select(item => item.Code)], token);
            var equipmentRows = Enum.GetValues<EquipmentSlotCode>().Select(slot => ((byte)slot,
                fields.ClassCode == (byte)CharacterClassCode.Archer && slot == EquipmentSlotCode.Shield
                    ? (object)DBNull.Value
                    : itemIdByCode[equippable.Single(item => item.Slot == (byte)slot && item.ImageNumber == fields.ClassCode + 1).Code])).ToList();
            await InsertCharacterEquipmentAsync(connection, transaction, id, equipmentRows, token);
            await ExecuteAsync(connection, transaction, "INSERT INTO CharacterLook (CharacterId, Dress, Pants, Eye, HairStyle, Mustache, Cloak, Helmet, Armor) VALUES (@id,@dress,@pants,@eye,@hair,@mustache,@cloak,@helmet,@armor)", token,
                ("@id", id), ("@dress", fields.Dress), ("@pants", fields.Pants), ("@eye", fields.Eye), ("@hair", fields.HairStyle), ("@mustache", fields.Mustache), ("@cloak", fields.Cloak), ("@helmet", fields.Helmet), ("@armor", fields.Armor));
            await ExecuteAsync(connection, transaction, "INSERT INTO CharacterRuntime (CharacterId, MapId, PositionX, PositionY) VALUES (@id,1,1312,896)", token, ("@id", id));
            // 시작 레벨에서 이미 조건을 만족하는 스킬은 생성과 동시에 습득 상태로 만든다.
            await InsertCharacterSkillsAsync(connection, transaction, id, await StartingSkillsAsync(fields.ClassCode, basic.Level, token), token);
            var response = Ok(id, request.RequestId);
            await CompleteReceiptAsync(connection, transaction, request.RequestId, response, token);
            await transaction.CommitAsync(token);
            return response;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception exception) { return FailFromDatabase<long>(exception, nameof(CreateAsync), 14, request.RequestId); }
    }

    public Task<CharacterServiceResponse<object>> DeleteAsync(CharacterDeleteRequest request, CancellationToken token)
        => RetryDatabaseFailureAsync(() => DeleteAttemptAsync(request, token), token);

    private async Task<CharacterServiceResponse<object>> DeleteAttemptAsync(CharacterDeleteRequest request, CancellationToken token)
    {
        if (!ValidRequestId(request.RequestId) || request.AccountId <= 0 || request.CharacterId <= 0 || string.IsNullOrWhiteSpace(request.NickName)) return Fail<object>(CharacterServiceResult.InvalidRequest, 16);
        try
        {
            using var writeLease = await DatabaseWriteGate.EnterAsync(dialect.Provider, token);
            await using var connection = await connections.OpenAsync("Game", token);
            await using var transaction = await dialect.BeginWriteTransactionAsync(connection, token);
            var hash = Hash(request); var prior = await ReceiptAsync<object>(connection, transaction, request.RequestId, "delete", hash, token);
            if (prior is not null) return prior;
            if (!await ReserveReceiptAsync(connection, transaction, request.RequestId, "delete", hash, token))
            { await transaction.RollbackAsync(token); return Fail<object>(CharacterServiceResult.DatabaseFailure, 16, request.RequestId); }
            var rows = await ExecuteAsync(connection, transaction, "UPDATE Character SET IsDelete=1 WHERE CharacterId=@id AND AccountId=@account AND Nickname=@name AND IsDelete=0 AND NOT EXISTS (SELECT 1 FROM CharacterRuntime WHERE CharacterId=@id AND OwnerId IS NOT NULL)", token, ("@id", request.CharacterId), ("@account", request.AccountId), ("@name", request.NickName));
            if (rows != 1) { await transaction.RollbackAsync(token); return Fail<object>(CharacterServiceResult.OwnershipMismatch, 16, request.RequestId); }
            await ExecuteAsync(connection, transaction, "UPDATE CharacterLook SET IsDelete=1 WHERE CharacterId=@id", token, ("@id", request.CharacterId));
            await ExecuteAsync(connection, transaction, "UPDATE CharacterItem SET Status=1 WHERE CharacterId=@id", token, ("@id", request.CharacterId));
            var response = Ok<object>(new(), request.RequestId); await CompleteReceiptAsync(connection, transaction, request.RequestId, response, token); await transaction.CommitAsync(token); return response;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception exception) { return FailFromDatabase<object>(exception, nameof(DeleteAsync), 16, request.RequestId); }
    }

    public async Task<CharacterServiceResponse<CharacterEntryData>> EntryAsync(CharacterEntryRequest request, CancellationToken token)
    {
        try
        {
            await using var connection = await connections.OpenAsync("Game", token); using var db = connections.CreateQueryFactory(connection);
            var entry = await db.Query("Character").Join("CharacterRuntime", "Character.CharacterId", "CharacterRuntime.CharacterId")
                .Where("Character.AccountId", request.AccountId).Where("Character.Nickname", request.NickName).Where("Character.IsDelete", 0)
                .Select("Character.AccountId", "Character.CharacterId", "Character.ChannelNum", "CharacterRuntime.MapId").FirstOrDefaultAsync<CharacterEntryData>();
            return entry is null ? Fail<CharacterEntryData>(CharacterServiceResult.NotFound, 11) : Ok(entry);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception exception) { return FailFromDatabase<CharacterEntryData>(exception, nameof(EntryAsync), 13); }
    }

    public Task<CharacterServiceResponse<RuntimeData>> AcquireAsync(RuntimeAcquireRequest request, CancellationToken token)
        => RetryDatabaseFailureAsync(() => AcquireAttemptAsync(request, token), token);

    private async Task<CharacterServiceResponse<RuntimeData>> AcquireAttemptAsync(RuntimeAcquireRequest request, CancellationToken token)
    {
        if (!ValidRequestId(request.RequestId) || !ValidOwner(request.OwnerId)) return Fail<RuntimeData>(CharacterServiceResult.InvalidRequest);
        try
        {
            using var writeLease = await DatabaseWriteGate.EnterAsync(dialect.Provider, token);
            var catalog = await EquipmentCatalogAsync(token);
            await using var connection = await connections.OpenAsync("Game", token); await using var transaction = await dialect.BeginWriteTransactionAsync(connection, token);
            var now = await dialect.GetDatabaseUnixMillisecondsAsync(connection, transaction, token); var expiry = now + options.WriterLeaseSeconds * 1000L;
            var rows = await ExecuteAsync(connection, transaction, "UPDATE CharacterRuntime SET OwnerId=@owner, OwnerEpoch=OwnerEpoch+1, LeaseExpiresAtUnixMs=@expiry WHERE CharacterId=@id AND (OwnerId IS NULL OR LeaseExpiresAtUnixMs < @now)", token, ("@owner", request.OwnerId), ("@expiry", expiry), ("@id", request.CharacterId), ("@now", now));
            if (rows != 1) { await transaction.RollbackAsync(token); return Fail<RuntimeData>(CharacterServiceResult.Busy); }
            var data = await RuntimeAsync(connection, transaction, request.CharacterId, token);
            data.Equipment = await EquipmentAsync(connection, transaction, request.CharacterId, catalog, token);
            await transaction.CommitAsync(token); return Ok(data, request.RequestId);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception exception) { return FailFromDatabase<RuntimeData>(exception, nameof(AcquireAsync), id: request.RequestId); }
    }

    public Task<CharacterServiceResponse<RuntimeData>> SaveAsync(RuntimeSaveRequest request, CancellationToken token)
        => RetryDatabaseFailureAsync(() => SaveAttemptAsync(request, token), token);

    private async Task<CharacterServiceResponse<RuntimeData>> SaveAttemptAsync(RuntimeSaveRequest request, CancellationToken token)
    {
        if (!ValidRequestId(request.RequestId) || !ValidOwner(request.OwnerId) || request.MapId <= 0 || !float.IsFinite(request.PositionX) || !float.IsFinite(request.PositionY) || request.Hp < 0 || request.DeadAtUnixMs < 0) return Fail<RuntimeData>(CharacterServiceResult.InvalidRequest);
        try
        {
            using var writeLease = await DatabaseWriteGate.EnterAsync(dialect.Provider, token);
            await using var connection = await connections.OpenAsync("Game", token); await using var transaction = await dialect.BeginWriteTransactionAsync(connection, token);
            var payloadHash = Hash(request);
            var existing = await ReceiptAsync<RuntimeData>(connection, transaction, request.RequestId, "runtime-save", payloadHash, token);
            if (existing is not null) return existing;
            if (!await ReserveReceiptAsync(connection, transaction, request.RequestId, "runtime-save", payloadHash, token))
            { await transaction.RollbackAsync(token); return Fail<RuntimeData>(CharacterServiceResult.DatabaseFailure, id: request.RequestId); }
            var now = await dialect.GetDatabaseUnixMillisecondsAsync(connection, transaction, token); var expiry = now + options.WriterLeaseSeconds * 1000L;
            var rows = await ExecuteAsync(connection, transaction, "UPDATE CharacterRuntime SET MapId=@map,PositionX=@x,PositionY=@y,Hp=@hp,DeadAtUnixMs=@dead,StateVersion=StateVersion+1,LeaseExpiresAtUnixMs=@expiry WHERE CharacterId=@id AND OwnerId=@owner AND OwnerEpoch=@epoch AND StateVersion=@version AND LeaseExpiresAtUnixMs>=@now", token, ("@map", request.MapId), ("@x", request.PositionX), ("@y", request.PositionY), ("@hp", request.Hp), ("@dead", request.DeadAtUnixMs), ("@expiry", expiry), ("@id", request.CharacterId), ("@owner", request.OwnerId), ("@epoch", request.OwnerEpoch), ("@version", request.ExpectedVersion), ("@now", now));
            if (rows != 1) { await transaction.RollbackAsync(token); return Fail<RuntimeData>(CharacterServiceResult.VersionConflict); }
            var data = await RuntimeAsync(connection, transaction, request.CharacterId, token);
            var response = Ok(data, request.RequestId);
            await CompleteReceiptAsync(connection, transaction, request.RequestId, response, token);
            await transaction.CommitAsync(token);
            return response;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception exception) { return FailFromDatabase<RuntimeData>(exception, nameof(SaveAsync), id: request.RequestId); }
    }

    public async Task<CharacterServiceResponse<object>> ReleaseAsync(RuntimeLeaseRequest request, CancellationToken token)
    {
        try { using var writeLease = await DatabaseWriteGate.EnterAsync(dialect.Provider, token); await using var c = await connections.OpenAsync("Game", token); await ExecuteAsync(c, null, "UPDATE CharacterRuntime SET OwnerId=NULL, LeaseExpiresAtUnixMs=NULL WHERE CharacterId=@id AND OwnerId=@owner AND OwnerEpoch=@epoch", token, ("@id", request.CharacterId), ("@owner", request.OwnerId), ("@epoch", request.OwnerEpoch)); return Ok<object>(new()); }
        catch (OperationCanceledException) { throw; }
        catch (Exception exception) { return FailFromDatabase<object>(exception, nameof(ReleaseAsync), id: request.RequestId); }
    }

    public async Task<CharacterServiceResponse<EquipmentStateData>> LoadEquipmentAsync(EquipmentLoadRequest request, CancellationToken token)
    {
        if (request.CharacterId <= 0) return Fail<EquipmentStateData>(CharacterServiceResult.InvalidRequest);
        try
        {
            var catalog = await EquipmentCatalogAsync(token);
            await using var connection = await connections.OpenAsync("Game", token);
            var state = await EquipmentAsync(connection, null, request.CharacterId, catalog, token);
            return Ok(state);
        }
        catch (KeyNotFoundException) { return Fail<EquipmentStateData>(CharacterServiceResult.NotFound); }
        catch (OperationCanceledException) { throw; }
        catch (Exception exception) { return FailFromDatabase<EquipmentStateData>(exception, nameof(LoadEquipmentAsync)); }
    }

    public Task<CharacterServiceResponse<EquipmentStateData>> ChangeEquipmentAsync(EquipmentSaveRequest request, CancellationToken token)
        => RetryDatabaseFailureAsync(() => ChangeEquipmentAttemptAsync(request, token), token);

    private async Task<CharacterServiceResponse<EquipmentStateData>> ChangeEquipmentAttemptAsync(EquipmentSaveRequest request, CancellationToken token)
    {
        if (!ValidRequestId(request.CommandId) || request.CharacterId <= 0 || !ValidOwner(request.OwnerId)
            || request.OwnerEpoch <= 0 || !Enum.IsDefined((EquipmentSlotCode)request.Slot)
            || request.CharacterItemId < 0 || request.ExpectedVersion < 0)
            return Fail<EquipmentStateData>(CharacterServiceResult.InvalidRequest, id: request.CommandId);
        try
        {
            using var writeLease = await DatabaseWriteGate.EnterAsync(dialect.Provider, token);
            var catalog = await EquipmentCatalogAsync(token);
            EquipmentMaster? requestedMaster = null;
            await using var connection = await connections.OpenAsync("Game", token);
            await using var transaction = await dialect.BeginWriteTransactionAsync(connection, token);
            var payloadHash = Hash(request);
            var existing = await ReceiptAsync<EquipmentStateData>(connection, transaction, request.CommandId, "equipment-change", payloadHash, token);
            if (existing is not null) return existing;
            if (!await ReserveReceiptAsync(connection, transaction, request.CommandId, "equipment-change", payloadHash, token))
            { await transaction.RollbackAsync(token); return Fail<EquipmentStateData>(CharacterServiceResult.DatabaseFailure, id: request.CommandId); }

            var now = await dialect.GetDatabaseUnixMillisecondsAsync(connection, transaction, token);
            var level = await ScalarAsync(connection, transaction,
                "SELECT Level FROM Character JOIN CharacterRuntime ON Character.CharacterId=CharacterRuntime.CharacterId WHERE Character.CharacterId=@id AND Character.IsDelete=0 AND CharacterRuntime.OwnerId=@owner AND CharacterRuntime.OwnerEpoch=@epoch AND CharacterRuntime.LeaseExpiresAtUnixMs>=@now",
                token, ("@id", request.CharacterId), ("@owner", request.OwnerId), ("@epoch", request.OwnerEpoch), ("@now", now));
            if (level is null)
            {
                await transaction.RollbackAsync(token);
                return Fail<EquipmentStateData>(CharacterServiceResult.OwnershipMismatch, id: request.CommandId);
            }

            if (request.CharacterItemId > 0)
            {
                var ownedCode = await ScalarAsync(connection, transaction,
                    "SELECT Code FROM CharacterItem WHERE CharacterItemId=@item AND CharacterId=@id AND Status=0", token,
                    ("@item", request.CharacterItemId), ("@id", request.CharacterId));
                requestedMaster = ownedCode is null ? null : catalog.SingleOrDefault(item => item.Code == Convert.ToInt32(ownedCode));
                if (requestedMaster is null || requestedMaster.Slot != request.Slot || requestedMaster.LimitLevel > Convert.ToInt32(level))
                {
                    await transaction.RollbackAsync(token);
                    return Fail<EquipmentStateData>(CharacterServiceResult.InvalidRequest, id: request.CommandId);
                }
            }

            object itemValue = request.CharacterItemId == 0 ? DBNull.Value : request.CharacterItemId;
            var rows = await ExecuteAsync(connection, transaction,
                "UPDATE CharacterEquipment SET CharacterItemId=@item, Version=Version+1 WHERE CharacterId=@id AND Slot=@slot AND Version=@version",
                token, ("@item", itemValue), ("@id", request.CharacterId), ("@slot", request.Slot), ("@version", request.ExpectedVersion));
            if (rows != 1)
            {
                await transaction.RollbackAsync(token);
                return Fail<EquipmentStateData>(CharacterServiceResult.VersionConflict, id: request.CommandId);
            }

            var state = await EquipmentAsync(connection, transaction, request.CharacterId, catalog, token);
            var response = Ok(state, request.CommandId);
            await CompleteReceiptAsync(connection, transaction, request.CommandId, response, token);
            await transaction.CommitAsync(token);
            return response;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception exception) { return FailFromDatabase<EquipmentStateData>(exception, nameof(ChangeEquipmentAsync), id: request.CommandId); }
    }

    private async Task<CharacterServiceResponse<T>?> ReceiptAsync<T>(DbConnection c, DbTransaction t, string id, string operation, string hash, CancellationToken token)
    {
        await using var cmd = Command(c, t, "SELECT Operation,PayloadHash,ResponseJson FROM OperationReceipt WHERE RequestId=@id"); Add(cmd, "@id", id); await using var reader = await cmd.ExecuteReaderAsync(token);
        if (!await reader.ReadAsync(token)) return null;
        if (reader.GetString(0) != operation || reader.GetString(1) != hash) return Fail<T>(CharacterServiceResult.RequestConflict, 29, id);
        return JsonSerializer.Deserialize<CharacterServiceResponse<T>>(reader.GetString(2));
    }
    /// <summary>같은 RequestId를 다른 요청이 먼저 예약했으면 false다. 재시도가 그 요청이 남긴 영수증을 그대로 재생한다.</summary>
    private async Task<bool> ReserveReceiptAsync(DbConnection c, DbTransaction t, string id, string operation, string hash, CancellationToken token)
    {
        try
        {
            await ExecuteAsync(c, t, "INSERT INTO OperationReceipt (RequestId,Operation,PayloadHash,ResponseJson,CompletedAtUnixMs) VALUES (@id,@operation,@hash,'',0)", token, ("@id", id), ("@operation", operation), ("@hash", hash));
            return true;
        }
        catch (Exception exception) when (dialect.Classify(exception) == DatabaseErrorKind.DuplicateKey)
        {
            _logger.LogWarning(exception, "[CharacterRepository.ReserveReceipt] Same RequestId is already in progress. Operation: {Operation} RequestId: {RequestId}", operation, id);
            return false;
        }
    }
    private async Task CompleteReceiptAsync<T>(DbConnection c, DbTransaction t, string id, CharacterServiceResponse<T> response, CancellationToken token)
    { await ExecuteAsync(c, t, "UPDATE OperationReceipt SET ResponseJson=@json,CompletedAtUnixMs=@time WHERE RequestId=@id", token, ("@id", id), ("@json", JsonSerializer.Serialize(response)), ("@time", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds())); }
    private async Task<RuntimeData> RuntimeAsync(DbConnection c, DbTransaction? t, long id, CancellationToken token)
    {
        RuntimeData data;
        await using (var cmd = Command(c, t, "SELECT CharacterRuntime.MapId,CharacterRuntime.PositionX,CharacterRuntime.PositionY,CharacterRuntime.StateVersion,CharacterRuntime.OwnerEpoch,CharacterRuntime.Hp,CharacterRuntime.DeadAtUnixMs,Character.Level,Character.Exp,Character.Gold FROM CharacterRuntime JOIN Character ON Character.CharacterId=CharacterRuntime.CharacterId WHERE CharacterRuntime.CharacterId=@id"))
        {
            Add(cmd, "@id", id);
            await using var r = await cmd.ExecuteReaderAsync(token);
            if (!await r.ReadAsync(token)) throw new InvalidOperationException();
            data = new RuntimeData
            {
                MapId = r.GetInt32(0),
                PositionX = Convert.ToSingle(r.GetValue(1)),
                PositionY = Convert.ToSingle(r.GetValue(2)),
                StateVersion = r.GetInt64(3),
                OwnerEpoch = r.GetInt64(4),
                Hp = Convert.ToInt32(r.GetValue(5)),
                DeadAtUnixMs = Convert.ToInt64(r.GetValue(6)),
                Level = Convert.ToInt32(r.GetValue(7)),
                Exp = Convert.ToInt64(r.GetValue(8)),
                Gold = Convert.ToInt64(r.GetValue(9)),
            };
        }

        await using (var cmd = Command(c, t, "SELECT SkillId FROM CharacterSkill WHERE CharacterId=@id ORDER BY SkillId"))
        {
            Add(cmd, "@id", id);
            await using var r = await cmd.ExecuteReaderAsync(token);
            while (await r.ReadAsync(token)) data.LearnedSkillIds.Add(Convert.ToInt32(r.GetValue(0)));
        }

        return data;
    }
    private async Task<Basic> BasicAsync(CancellationToken token) { await using var c=await connections.OpenReadAsync("Master",token); await using var cmd=Command(c,null,"SELECT Exp,Level,Hp,Mp,LocationX,LocationY,Gold FROM CharacterInfo WHERE Code=0"); await using var r=await cmd.ExecuteReaderAsync(token); if(!await r.ReadAsync(token)) throw new InvalidOperationException(); return new Basic(r.GetInt32(0),r.GetInt32(1),r.GetInt32(2),r.GetInt32(3),r.GetInt32(4),r.GetInt32(5),r.GetInt64(6)); }
    private async Task<long> InsertCharacterAsync(DbConnection c, DbTransaction t, long account, CharacterCreateData character, Basic b, CancellationToken token) { var sql="INSERT INTO Character (AccountId,Nickname,BodyType,ClassCode,Exp,Level,Hp,Mp,LocationX,LocationY,Gold) VALUES (@account,@name,@body,@class,@exp,@level,@hp,@mp,@x,@y,@gold)"+(dialect.Provider==DatabaseProvider.PostgreSql?" RETURNING CharacterId":""); await using var cmd=Command(c,t,sql); Add(cmd,"@account",account);Add(cmd,"@name",character.Nickname.Trim());Add(cmd,"@body",character.BodyType);Add(cmd,"@class",character.ClassCode);Add(cmd,"@exp",b.Exp);Add(cmd,"@level",b.Level);Add(cmd,"@hp",b.Hp);Add(cmd,"@mp",b.Mp);Add(cmd,"@x",b.X);Add(cmd,"@y",b.Y);Add(cmd,"@gold",b.Gold); if(dialect.Provider==DatabaseProvider.PostgreSql)return Convert.ToInt64(await cmd.ExecuteScalarAsync(token)); await cmd.ExecuteNonQueryAsync(token); await using var id=Command(c,t,dialect.Provider==DatabaseProvider.Sqlite?"SELECT last_insert_rowid()":"SELECT LAST_INSERT_ID()");return Convert.ToInt64(await id.ExecuteScalarAsync(token)); }
    /// <summary>
    /// 아이템 여러 줄을 INSERT 한 번으로 넣는다. 세 provider 모두 같은 여러 줄 VALUES 문법을 받는다.
    /// 생성된 키는 여기서 받지 않는다 — 줄마다 키를 되묻는 것이 예전 왕복 폭증의 원인이었고,
    /// 필요한 곳은 <see cref="CharacterItemIdsByCodeAsync"/>로 한 번에 되읽는다.
    /// </summary>
    private Task<int> InsertCharacterItemsAsync(DbConnection c, DbTransaction t, long characterId, IReadOnlyList<int> codes, CancellationToken token)
    {
        var values = string.Join(",", codes.Select((_, index) => $"(@id,@code{index})"));
        var parameters = new List<(string, object)> { ("@id", characterId) };
        parameters.AddRange(codes.Select((code, index) => ($"@code{index}", (object)code)));
        return ExecuteAsync(c, t, $"INSERT INTO CharacterItem (CharacterId,Code) VALUES {values}", token, [.. parameters]);
    }

    /// <summary>방금 넣은 아이템의 Code를 CharacterItemId로 되돌린다. 코드 값은 기획 자료라 문자열로 이어 붙여도 안전하다.</summary>
    private async Task<Dictionary<int, long>> CharacterItemIdsByCodeAsync(DbConnection c, DbTransaction t, long characterId, IReadOnlyList<int> codes, CancellationToken token)
    {
        var filter = string.Join(",", codes.Select(code => code.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        await using var cmd = Command(c, t, $"SELECT CharacterItemId,Code FROM CharacterItem WHERE CharacterId=@id AND Code IN ({filter})");
        Add(cmd, "@id", characterId);
        await using var reader = await cmd.ExecuteReaderAsync(token);
        var map = new Dictionary<int, long>();
        while (await reader.ReadAsync(token)) map[Convert.ToInt32(reader.GetValue(1))] = reader.GetInt64(0);
        return map;
    }

    private Task<int> InsertCharacterEquipmentAsync(DbConnection c, DbTransaction t, long characterId, IReadOnlyList<(byte Slot, object ItemId)> rows, CancellationToken token)
    {
        var values = string.Join(",", rows.Select((_, index) => $"(@id,@slot{index},@item{index},0)"));
        var parameters = new List<(string, object)> { ("@id", characterId) };
        for (var index = 0; index < rows.Count; index++) { parameters.Add(($"@slot{index}", rows[index].Slot)); parameters.Add(($"@item{index}", rows[index].ItemId)); }
        return ExecuteAsync(c, t, $"INSERT INTO CharacterEquipment (CharacterId, Slot, CharacterItemId, Version) VALUES {values}", token, [.. parameters]);
    }

    private Task<int> InsertCharacterSkillsAsync(DbConnection c, DbTransaction t, long characterId, IReadOnlyList<int> skillIds, CancellationToken token)
    {
        if (skillIds.Count == 0) return Task.FromResult(0);
        var values = string.Join(",", skillIds.Select((_, index) => $"(@id,@skill{index},1,@now)"));
        var parameters = new List<(string, object)> { ("@id", characterId), ("@now", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()) };
        parameters.AddRange(skillIds.Select((skillId, index) => ($"@skill{index}", (object)skillId)));
        return ExecuteAsync(c, t, $"INSERT INTO CharacterSkill (CharacterId, SkillId, SkillLevel, LearnedAtUnixMs) VALUES {values}", token, [.. parameters]);
    }

    private DbCommand Command(DbConnection c, DbTransaction? t, string sql) { var cmd=c.CreateCommand();cmd.Transaction=t;cmd.CommandText=SqlIdentifierQuoter.Quote(sql, dialect, SqlIdentifiers);return cmd; }
    private async Task<int> ExecuteAsync(DbConnection c, DbTransaction? t, string sql,CancellationToken token,params (string,object)[] ps) { await using var cmd=Command(c,t,sql);foreach(var p in ps)Add(cmd,p.Item1,p.Item2);return await cmd.ExecuteNonQueryAsync(token); }
    private async Task<object?> ScalarAsync(DbConnection c, DbTransaction? t, string sql, CancellationToken token, params (string,object)[] ps) { await using var cmd=Command(c,t,sql);foreach(var p in ps)Add(cmd,p.Item1,p.Item2);return await cmd.ExecuteScalarAsync(token); }
    private static void Add(DbCommand c,string name,object value){var p=c.CreateParameter();p.ParameterName=name;p.Value=value;c.Parameters.Add(p);}

    /// <summary>
    /// 인벤토리에 보일 수 있는 아이템 정의 전체다. 장비 7종과 드롭으로 얻는 재료가 들어간다.
    /// 캐릭터 생성 시 넣는 외형 아이템(Type="BasicLook")은 인벤토리 아이템이 아니라 여기서 빠진다.
    /// </summary>
    /// <summary>이 직업이 시작 레벨에서 바로 쓸 수 있는 스킬. 스킬 정의의 원본은 Master DB다.</summary>
    private async Task<List<int>> StartingSkillsAsync(byte classCode, int level, CancellationToken token)
    {
        await using var connection = await connections.OpenReadAsync("Master", token);
        await using var command = Command(connection, null, "SELECT SkillId FROM Skill WHERE Enabled=1 AND RequiredLevel<=@level AND (ClassCode=@class OR ClassCode=255) ORDER BY SkillId");
        Add(command, "@level", level);
        Add(command, "@class", (int)classCode);
        await using var reader = await command.ExecuteReaderAsync(token);
        var skills = new List<int>();
        while (await reader.ReadAsync(token)) skills.Add(Convert.ToInt32(reader.GetValue(0)));
        return skills;
    }

    private async Task<List<EquipmentMaster>> EquipmentCatalogAsync(CancellationToken token)
    {
        await using var connection = await connections.OpenReadAsync("Master", token);
        using var db = connections.CreateQueryFactory(connection);
        var items = (await db.Query("Item").WhereIn("Type", InventoryTypes)
            .Select("Code", "Type", "Name", "LimitLevel", "ImageNumber", "Rarity", "Attack", "Defence", "MaxStack").GetAsync<EquipmentMaster>()).ToList();
        foreach (var item in items) item.Slot = SlotOf(item.Type) ?? EquipmentItemData.NoSlot;
        return items;
    }

    private async Task<EquipmentStateData> EquipmentAsync(DbConnection connection, DbTransaction? transaction,
        long characterId, IReadOnlyList<EquipmentMaster> catalog, CancellationToken token)
    {
        CharacterIdentity identity;
        await using (var command = Command(connection, transaction,
                         "SELECT BodyType,ClassCode,Gold FROM Character WHERE CharacterId=@id AND IsDelete=0"))
        {
            Add(command, "@id", characterId);
            await using var reader = await command.ExecuteReaderAsync(token);
            if (!await reader.ReadAsync(token)) throw new KeyNotFoundException();
            identity = new CharacterIdentity(Convert.ToByte(reader.GetValue(0)), Convert.ToByte(reader.GetValue(1)), reader.GetInt64(2));
        }

        // CharacterLook에는 기존처럼 외형 아이템 코드를 저장하고, 전송할 때만 그림 번호로 바꾼다.
        int hairCode;
        await using (var command = Command(connection, transaction, "SELECT HairStyle FROM CharacterLook WHERE CharacterId=@id AND IsDelete=0"))
        {
            Add(command, "@id", characterId);
            hairCode = Convert.ToInt32(await command.ExecuteScalarAsync(token));
        }
        var defaults = await DefaultsAsync(token);
        if (defaults.Result != 0) throw new InvalidDataException("외형 목록을 읽지 못했다.");
        var hair = defaults.Data!.HairStyles.SingleOrDefault(item => item.Code == hairCode)
            ?? throw new InvalidDataException("저장된 머리 외형 코드가 마스터에 없다.");

        var owned = new List<OwnedItem>();
        await using (var command = Command(connection, transaction,
                         "SELECT CharacterItemId,Code,EnhanceLevel,Quantity FROM CharacterItem WHERE CharacterId=@id AND Status=0"))
        {
            Add(command, "@id", characterId);
            await using var reader = await command.ExecuteReaderAsync(token);
            while (await reader.ReadAsync(token)) owned.Add(new OwnedItem(reader.GetInt64(0), Convert.ToInt32(reader.GetValue(1)), Convert.ToInt32(reader.GetValue(2)), Convert.ToInt32(reader.GetValue(3))));
        }

        var equipped = new List<EquipmentSlotData>();
        await using (var command = Command(connection, transaction,
                         "SELECT Slot,CharacterItemId,Version FROM CharacterEquipment WHERE CharacterId=@id ORDER BY Slot"))
        {
            Add(command, "@id", characterId);
            await using var reader = await command.ExecuteReaderAsync(token);
            while (await reader.ReadAsync(token))
                equipped.Add(new EquipmentSlotData
                {
                    Slot = Convert.ToByte(reader.GetValue(0)),
                    CharacterItemId = reader.IsDBNull(1) ? 0 : reader.GetInt64(1),
                    Version = reader.GetInt64(2),
                });
        }

        if (equipped.Count != Enum.GetValues<EquipmentSlotCode>().Length) throw new InvalidDataException();
        var catalogByCode = catalog.ToDictionary(item => item.Code);
        var inventory = owned.Where(item => catalogByCode.ContainsKey(item.Code)).Select(item =>
        {
            var master = catalogByCode[item.Code];
            return new EquipmentItemData
            {
                CharacterItemId = item.CharacterItemId,
                Code = item.Code,
                Slot = master.Slot,
                Name = master.Name,
                ResourceVariant = master.ImageNumber,
                LimitLevel = master.LimitLevel,
                Rarity = master.Rarity,
                EnhanceLevel = item.EnhanceLevel,
                Attack = master.Attack,
                Defence = master.Defence,
                Quantity = item.Quantity,
                MaxStack = master.MaxStack,
            };
        }).OrderBy(item => item.Slot).ThenBy(item => item.ResourceVariant).ThenBy(item => item.Code).ToArray();

        int Variant(EquipmentSlotCode slot)
        {
            var itemId = equipped.Single(value => value.Slot == (byte)slot).CharacterItemId;
            return inventory.SingleOrDefault(value => value.CharacterItemId == itemId)?.ResourceVariant ?? 0;
        }

        return new EquipmentStateData
        {
            CharacterId = characterId,
            Items = inventory,
            Equipped = equipped.ToArray(),
            Gold = identity.Gold,
            Appearance = new PlayerAppearance
            {
                BodyType = identity.BodyType,
                HairStyle = hair.ImageNumber,
                ClassCode = identity.ClassCode,
                Hat = Variant(EquipmentSlotCode.Hat),
                Top = Variant(EquipmentSlotCode.Top),
                Bottom = Variant(EquipmentSlotCode.Bottom),
                Shield = Variant(EquipmentSlotCode.Shield),
                Weapon = Variant(EquipmentSlotCode.Weapon),
                Version = equipped.Sum(value => value.Version),
            },
        };
    }

    private static bool CompleteCatalog(IReadOnlyCollection<EquipmentMaster> catalog)
        => Enum.GetValues<EquipmentSlotCode>().All(slot => Enumerable.Range(1, 3)
            .All(variant => catalog.Count(item => item.Slot == (byte)slot && item.ImageNumber == variant) == 1));

    /// <summary>장착 가능한 장비만 고른다. 캐릭터 생성 시 기본 장비를 채울 때 쓴다.</summary>
    private static List<EquipmentMaster> Equippable(IEnumerable<EquipmentMaster> catalog)
        => catalog.Where(item => item.Slot != EquipmentItemData.NoSlot).ToList();

    private static byte? SlotOf(string type) => type switch
    {
        "Hat" => (byte)EquipmentSlotCode.Hat,
        "Top" => (byte)EquipmentSlotCode.Top,
        "Bottom" => (byte)EquipmentSlotCode.Bottom,
        "Shield" => (byte)EquipmentSlotCode.Shield,
        "Weapon" => (byte)EquipmentSlotCode.Weapon,
        "Accessory" => (byte)EquipmentSlotCode.Accessory,
        "Gem" => (byte)EquipmentSlotCode.Gem,
        _ => null,
    };

    private const string RepositoryName = "character";
    private static readonly string[] InventoryTypes = ["Hat", "Top", "Bottom", "Shield", "Weapon", "Accessory", "Gem", "Material"];
    private async Task<CharacterServiceResponse<T>> RetryDatabaseFailureAsync<T>(Func<Task<CharacterServiceResponse<T>>> action, CancellationToken token)
    {
        CharacterServiceResponse<T>? last = null;
        for (var attempt = 1; attempt <= 3; attempt++)
        {
            token.ThrowIfCancellationRequested();
            last = await action();
            if (last.Result != (int)CharacterServiceResult.DatabaseFailure || attempt == 3)
            {
                return last;
            }

            _metrics.TransactionRetried(RepositoryName);
            await Task.Delay(RetryDelay(attempt), token);
        }

        return last!;
    }

    /// <summary>지수 백오프 + 지터. 같은 순간에 실패한 요청들이 한꺼번에 다시 몰리지 않게 한다.</summary>
    private static TimeSpan RetryDelay(int attempt) => TimeSpan.FromMilliseconds(20 * (1 << (attempt - 1)) + Random.Shared.Next(0, 20));

    /// <summary>DB 예외를 분류해 로그로 남긴다. 중복키는 다시 걸어도 같은 결과이므로 재시도 대상인 DatabaseFailure로 뭉개지 않는다.</summary>
    private CharacterServiceResponse<T> FailFromDatabase<T>(Exception exception, string operation, int error = 0, string id = "")
    {
        var kind = dialect.Classify(exception);
        _metrics.DatabaseError(RepositoryName, kind);
        if (LogThrottle.Shared.TryPass($"db:CharacterRepository:{operation}:{kind}", out var suppressed))
            _logger.LogError(exception, "[CharacterRepository.{Operation}] Database exception. Kind: {Kind} RequestId: {RequestId} Suppressed: {Suppressed}", operation, kind, id, suppressed);
        return Fail<T>(kind == DatabaseErrorKind.DuplicateKey ? CharacterServiceResult.RequestConflict : CharacterServiceResult.DatabaseFailure, error, id);
    }
    private static CharacterServiceResponse<T> Ok<T>(T data,string requestId="")=>new(){Result=0,Data=data,RequestId=requestId}; private static CharacterServiceResponse<T> Fail<T>(CharacterServiceResult result,int error=0,string id="")=>new(){Result=(int)result,CharacterErrorCode=error,RequestId=id}; private static bool ValidRequestId(string id)=>Guid.TryParseExact(id,"N",out _); private static bool ValidOwner(string id)=>!string.IsNullOrWhiteSpace(id)&&id.Length<=96; private static string Hash<T>(T value)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(value)))).ToLowerInvariant(); private static bool SameLook(CharacterDefaultsData d,CharacterCreateData c)=>d.Eye==c.Eye&&d.Armor==c.Armor&&d.Helmet==c.Helmet&&d.HairStyles.Any(hair => hair.Code == c.HairStyle)&&d.Cloak==c.Cloak&&d.Dress==c.Dress&&d.Pants==c.Pants&&d.Mustache==c.Mustache;
    private sealed class BasicLook { public int Code {get;set;} public int Type {get;set;} }
    private sealed class EquipmentMaster { public int Code { get; set; } public string Type { get; set; } = string.Empty; public string Name { get; set; } = string.Empty; public int LimitLevel { get; set; } public int ImageNumber { get; set; } public int Rarity { get; set; } public int Attack { get; set; } public int Defence { get; set; } public int MaxStack { get; set; } public byte Slot { get; set; } }
    private sealed record OwnedItem(long CharacterItemId, int Code, int EnhanceLevel, int Quantity);
    private sealed record CharacterIdentity(byte BodyType, byte ClassCode, long Gold);
    private sealed record Basic(int Exp,int Level,int Hp,int Mp,int X,int Y,long Gold);
}
