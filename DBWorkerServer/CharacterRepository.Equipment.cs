using System.Data.Common;
using SharedPersistence;
using SharedProtocol;
using SqlKata.Execution;

namespace DBWorkerServer;

// 장비·인벤토리 조회와 장착 변경. 아이템 정의는 Master DB, 소유와 장착 상태는 Game DB에 있다.
public sealed partial class CharacterRepository
{
    internal static readonly string[] InventoryTypes = ["Hat", "Top", "Bottom", "Shield", "Weapon", "Accessory", "Gem", "Material"];

    public async Task<CharacterServiceResponse<EquipmentStateData>> LoadEquipmentAsync(EquipmentLoadRequest request,
        CancellationToken token)
    {
        if (request.CharacterId <= 0)
        {
            return Fail<EquipmentStateData>(CharacterServiceResult.InvalidRequest);
        }

        try
        {
            var catalog = await EquipmentCatalogAsync(token);
            await using var connection = await connections.OpenAsync("Game", token);
            var state = await EquipmentAsync(connection, null, request.CharacterId, catalog, token);
            return Ok(state);
        }
        catch (KeyNotFoundException)
        {
            return Fail<EquipmentStateData>(CharacterServiceResult.NotFound);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            return FailFromDatabase<EquipmentStateData>(exception, nameof(LoadEquipmentAsync));
        }
    }

    public Task<CharacterServiceResponse<EquipmentStateData>> ChangeEquipmentAsync(EquipmentSaveRequest request, CancellationToken token)
        => RetryDatabaseFailureAsync(() => ChangeEquipmentAttemptAsync(request, token), token);

    private async Task<CharacterServiceResponse<EquipmentStateData>> ChangeEquipmentAttemptAsync(EquipmentSaveRequest request,
        CancellationToken token)
    {
        if (!ValidRequestId(request.CommandId) || request.CharacterId <= 0 || !ValidOwner(request.OwnerId)
            || request.OwnerEpoch <= 0 || !Enum.IsDefined((EquipmentSlotCode)request.Slot)
            || request.CharacterItemId < 0 || request.ExpectedVersion < 0)
        {
            return Fail<EquipmentStateData>(CharacterServiceResult.InvalidRequest, id: request.CommandId);
        }

        try
        {
            using var writeLease = await DatabaseWriteGate.EnterAsync(dialect.Provider, token);
            var catalog = await EquipmentCatalogAsync(token);
            await using var connection = await connections.OpenAsync("Game", token);
            await using var transaction = await dialect.BeginWriteTransactionAsync(connection, token);

            var payloadHash = Hash(request);
            var existing = await ReceiptAsync<EquipmentStateData>(
                connection, transaction, request.CommandId, "equipment-change", payloadHash, token);
            if (existing is not null)
            {
                return existing;
            }

            if (!await ReserveReceiptAsync(connection, transaction, request.CommandId, "equipment-change", payloadHash, token))
            {
                await transaction.RollbackAsync(token);
                return Fail<EquipmentStateData>(CharacterServiceResult.DatabaseFailure, id: request.CommandId);
            }

            var now = await dialect.GetDatabaseUnixMillisecondsAsync(connection, transaction, token);
            var level = await ScalarAsync(connection, transaction,
                "SELECT Level FROM Character JOIN CharacterRuntime ON Character.CharacterId=CharacterRuntime.CharacterId"
                + " WHERE Character.CharacterId=@id AND Character.IsDelete=0 AND CharacterRuntime.OwnerId=@owner"
                + " AND CharacterRuntime.OwnerEpoch=@epoch AND CharacterRuntime.LeaseExpiresAtUnixMs>=@now",
                token, ("@id", request.CharacterId), ("@owner", request.OwnerId), ("@epoch", request.OwnerEpoch), ("@now", now));
            if (level is null)
            {
                await transaction.RollbackAsync(token);
                return Fail<EquipmentStateData>(CharacterServiceResult.OwnershipMismatch, id: request.CommandId);
            }

            if (request.CharacterItemId > 0 && !await CanEquipAsync(connection, transaction, request, catalog, level, token))
            {
                await transaction.RollbackAsync(token);
                return Fail<EquipmentStateData>(CharacterServiceResult.InvalidRequest, id: request.CommandId);
            }

            object itemValue = request.CharacterItemId == 0 ? DBNull.Value : request.CharacterItemId;
            var rows = await ExecuteAsync(connection, transaction,
                "UPDATE CharacterEquipment SET CharacterItemId=@item, Version=Version+1"
                + " WHERE CharacterId=@id AND Slot=@slot AND Version=@version",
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
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            return FailFromDatabase<EquipmentStateData>(exception, nameof(ChangeEquipmentAsync), id: request.CommandId);
        }
    }

    /// <summary>장착하려는 아이템이 이 캐릭터의 정상 아이템이고, 요청한 슬롯에 맞으며, 레벨 제한을 넘지 않는지 본다.</summary>
    private async Task<bool> CanEquipAsync(DbConnection connection, DbTransaction transaction, EquipmentSaveRequest request,
        IReadOnlyList<EquipmentMaster> catalog, object level, CancellationToken token)
    {
        var ownedCode = await ScalarAsync(connection, transaction,
            "SELECT Code FROM CharacterItem WHERE CharacterItemId=@item AND CharacterId=@id AND Status=0", token,
            ("@item", request.CharacterItemId), ("@id", request.CharacterId));
        var requestedMaster = ownedCode is null ? null : catalog.SingleOrDefault(item => item.Code == Convert.ToInt32(ownedCode));
        return requestedMaster is not null && requestedMaster.Slot == request.Slot && requestedMaster.LimitLevel <= Convert.ToInt32(level);
    }

    /// <summary>
    /// 인벤토리에 보일 수 있는 아이템 정의 전체다. 장비 7종과 드롭으로 얻는 재료가 들어간다.
    /// 캐릭터 생성 시 넣는 외형 아이템(Type="BasicLook")은 인벤토리 아이템이 아니라 여기서 빠진다.
    /// </summary>
    private async Task<List<EquipmentMaster>> EquipmentCatalogAsync(CancellationToken token)
    {
        await using var connection = await connections.OpenReadAsync("Master", token);
        using var db = connections.CreateQueryFactory(connection);

        var items = (await db.Query("Item")
            .WhereIn("Type", InventoryTypes)
            .Select("Code", "Type", "Name", "LimitLevel", "ImageNumber", "Rarity", "Attack", "Defence", "MaxStack")
            .GetAsync<EquipmentMaster>()).ToList();
        foreach (var item in items)
        {
            item.Slot = SlotOf(item.Type) ?? EquipmentItemData.NoSlot;
        }

        return items;
    }

    private async Task<EquipmentStateData> EquipmentAsync(DbConnection connection, DbTransaction? transaction,
        long characterId, IReadOnlyList<EquipmentMaster> catalog, CancellationToken token)
    {
        var identity = await ReadIdentityAsync(connection, transaction, characterId, token);
        var hair = await ReadHairStyleAsync(connection, transaction, characterId, token);
        var owned = await ReadOwnedItemsAsync(connection, transaction, characterId, token);
        var equipped = await ReadEquippedSlotsAsync(connection, transaction, characterId, token);

        if (equipped.Count != Enum.GetValues<EquipmentSlotCode>().Length)
        {
            throw new InvalidDataException();
        }

        var inventory = BuildInventory(owned, catalog);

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

    private async Task<CharacterIdentity> ReadIdentityAsync(DbConnection connection, DbTransaction? transaction, long characterId,
        CancellationToken token)
    {
        await using var command = Command(connection, transaction,
            "SELECT BodyType,ClassCode,Gold FROM Character WHERE CharacterId=@id AND IsDelete=0");
        Add(command, "@id", characterId);

        await using var reader = await command.ExecuteReaderAsync(token);
        if (!await reader.ReadAsync(token))
        {
            throw new KeyNotFoundException();
        }

        return new CharacterIdentity(Convert.ToByte(reader.GetValue(0)), Convert.ToByte(reader.GetValue(1)), reader.GetInt64(2));
    }

    private async Task<HairStyleOption> ReadHairStyleAsync(DbConnection connection, DbTransaction? transaction, long characterId,
        CancellationToken token)
    {
        // CharacterLook에는 기존처럼 외형 아이템 코드를 저장하고, 전송할 때만 그림 번호로 바꾼다.
        int hairCode;
        await using (var command = Command(connection, transaction,
            "SELECT HairStyle FROM CharacterLook WHERE CharacterId=@id AND IsDelete=0"))
        {
            Add(command, "@id", characterId);
            hairCode = Convert.ToInt32(await command.ExecuteScalarAsync(token));
        }

        var defaults = await DefaultsAsync(token);
        if (defaults.Result != 0)
        {
            throw new InvalidDataException("외형 목록을 읽지 못했다.");
        }

        return defaults.Data!.HairStyles.SingleOrDefault(item => item.Code == hairCode)
            ?? throw new InvalidDataException("저장된 머리 외형 코드가 마스터에 없다.");
    }

    private async Task<List<OwnedItem>> ReadOwnedItemsAsync(DbConnection connection, DbTransaction? transaction, long characterId,
        CancellationToken token)
    {
        await using var command = Command(connection, transaction,
            "SELECT CharacterItemId,Code,EnhanceLevel,Quantity FROM CharacterItem WHERE CharacterId=@id AND Status=0");
        Add(command, "@id", characterId);

        await using var reader = await command.ExecuteReaderAsync(token);
        var owned = new List<OwnedItem>();
        while (await reader.ReadAsync(token))
        {
            owned.Add(new OwnedItem(
                reader.GetInt64(0),
                Convert.ToInt32(reader.GetValue(1)),
                Convert.ToInt32(reader.GetValue(2)),
                Convert.ToInt32(reader.GetValue(3))));
        }

        return owned;
    }

    private async Task<List<EquipmentSlotData>> ReadEquippedSlotsAsync(DbConnection connection, DbTransaction? transaction,
        long characterId, CancellationToken token)
    {
        await using var command = Command(connection, transaction,
            "SELECT Slot,CharacterItemId,Version FROM CharacterEquipment WHERE CharacterId=@id ORDER BY Slot");
        Add(command, "@id", characterId);

        await using var reader = await command.ExecuteReaderAsync(token);
        var equipped = new List<EquipmentSlotData>();
        while (await reader.ReadAsync(token))
        {
            equipped.Add(new EquipmentSlotData
            {
                Slot = Convert.ToByte(reader.GetValue(0)),
                CharacterItemId = reader.IsDBNull(1) ? 0 : reader.GetInt64(1),
                Version = reader.GetInt64(2),
            });
        }

        return equipped;
    }

    /// <summary>소유 아이템에 마스터 정의를 붙여 전송용 인벤토리로 만든다. 정의가 없는 아이템은 빠진다.</summary>
    private static EquipmentItemData[] BuildInventory(IEnumerable<OwnedItem> owned, IReadOnlyList<EquipmentMaster> catalog)
    {
        var catalogByCode = catalog.ToDictionary(item => item.Code);
        return owned.Where(item => catalogByCode.ContainsKey(item.Code)).Select(item =>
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
    }

    private static bool CompleteCatalog(IReadOnlyCollection<EquipmentMaster> catalog)
        => Enum.GetValues<EquipmentSlotCode>().All(slot => Enumerable.Range(1, 3)
            .All(variant => catalog.Count(item => item.Slot == (byte)slot && item.ImageNumber == variant) == 1));

    /// <summary>장착 가능한 장비만 고른다. 캐릭터 생성 시 기본 장비를 채울 때 쓴다.</summary>
    private static List<EquipmentMaster> Equippable(IEnumerable<EquipmentMaster> catalog)
        => catalog.Where(item => item.Slot != EquipmentItemData.NoSlot).ToList();

    internal static byte? SlotOf(string type) => type switch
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

    private sealed class EquipmentMaster
    {
        public int Code { get; set; }
        public string Type { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public int LimitLevel { get; set; }
        public int ImageNumber { get; set; }
        public int Rarity { get; set; }
        public int Attack { get; set; }
        public int Defence { get; set; }
        public int MaxStack { get; set; }
        public byte Slot { get; set; }
    }

    private sealed record OwnedItem(long CharacterItemId, int Code, int EnhanceLevel, int Quantity);

    private sealed record CharacterIdentity(byte BodyType, byte ClassCode, long Gold);
}
