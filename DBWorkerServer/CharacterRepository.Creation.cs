using System.Data.Common;
using SharedPersistence;
using SharedProtocol;

namespace DBWorkerServer;

// 캐릭터 생성. 캐릭터 행·아이템·장비·외형·런타임·시작 스킬을 한 트랜잭션으로 넣는다.
public sealed partial class CharacterRepository
{
    public Task<CharacterServiceResponse<long>> CreateAsync(CharacterCreateRequest request, CancellationToken token)
        => RetryDatabaseFailureAsync(() => CreateAttemptAsync(request, token), token);

    private async Task<CharacterServiceResponse<long>> CreateAttemptAsync(CharacterCreateRequest request, CancellationToken token)
    {
        if (!IsValidCreateRequest(request))
        {
            return Fail<long>(CharacterServiceResult.InvalidRequest, 14);
        }

        try
        {
            using var writeLease = await DatabaseWriteGate.EnterAsync(dialect.Provider, token);

            var defaults = await DefaultsAsync(token);
            if (defaults.Result != 0 || !SameLook(defaults.Data!, request.Character))
            {
                return Fail<long>(CharacterServiceResult.InvalidRequest, 14);
            }

            var catalog = await EquipmentCatalogAsync(token);
            if (!CompleteCatalog(catalog))
            {
                return Fail<long>(CharacterServiceResult.NotFound, 26);
            }

            await using var connection = await connections.OpenAsync("Game", token);
            await using var transaction = await dialect.BeginWriteTransactionAsync(connection, token);

            var payloadHash = Hash(request);
            var existing = await ReceiptAsync<long>(connection, transaction, request.RequestId, "create", payloadHash, token);
            if (existing is not null)
            {
                return existing;
            }

            if (!await ReserveReceiptAsync(connection, transaction, request.RequestId, "create", payloadHash, token))
            {
                await transaction.RollbackAsync(token);
                return Fail<long>(CharacterServiceResult.DatabaseFailure, 14, request.RequestId);
            }

            var basic = await BasicAsync(token);
            var id = await InsertCharacterAsync(connection, transaction, request.AccountId, request.Character, basic, token);
            var fields = request.Character;

            await InsertStartingItemsAsync(connection, transaction, id, fields, catalog, token);
            await InsertCharacterLookAsync(connection, transaction, id, fields, token);
            await ExecuteAsync(connection, transaction,
                "INSERT INTO CharacterRuntime (CharacterId, MapId, PositionX, PositionY) VALUES (@id,1,1312,896)", token, ("@id", id));

            // 시작 레벨에서 이미 조건을 만족하는 스킬은 생성과 동시에 습득 상태로 만든다.
            var startingSkills = await StartingSkillsAsync(fields.ClassCode, basic.Level, token);
            await InsertCharacterSkillsAsync(connection, transaction, id, startingSkills, token);

            var response = Ok(id, request.RequestId);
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
            return FailFromDatabase<long>(exception, nameof(CreateAsync), 14, request.RequestId);
        }
    }

    private static bool IsValidCreateRequest(CharacterCreateRequest request)
        => ValidRequestId(request.RequestId) && request.AccountId > 0 && !string.IsNullOrWhiteSpace(request.Character.Nickname)
            && request.Character.Nickname.Trim().Length <= 8 && Enum.IsDefined((CharacterBodyType)request.Character.BodyType)
            && Enum.IsDefined((CharacterClassCode)request.Character.ClassCode);

    /// <summary>외형 아이템과 기본 장비를 인벤토리에 넣고, 직업에 맞는 장비를 장착 상태로 만든다.</summary>
    private async Task InsertStartingItemsAsync(DbConnection connection, DbTransaction transaction, long id,
        CharacterCreateData fields, IReadOnlyList<EquipmentMaster> catalog, CancellationToken token)
    {
        // 캐릭터 하나를 만드는 데 왕복이 50회를 넘던 자리다. 아이템 28줄을 한 줄씩 넣고
        // 그때마다 생성된 키를 따로 물었기 때문이다. 지금은 여러 줄 INSERT 한 번 + 키 조회 한 번이다.
        var appearanceCodes = new[]
        {
            fields.Dress, fields.Pants, fields.HairStyle, fields.Mustache, fields.Cloak, fields.Helmet, fields.Armor
        };
        var equippable = Equippable(catalog)
            .Where(item => item.ImageNumber is >= 1 and <= 3)
            .OrderBy(item => item.Slot)
            .ThenBy(item => item.ImageNumber)
            .ToList();

        await InsertCharacterItemsAsync(connection, transaction, id, [.. appearanceCodes, .. equippable.Select(item => item.Code)], token);
        var itemIdByCode = await CharacterItemIdsByCodeAsync(connection, transaction, id, [.. equippable.Select(item => item.Code)], token);

        var equipmentRows = Enum.GetValues<EquipmentSlotCode>().Select(slot => ((byte)slot,
            fields.ClassCode == (byte)CharacterClassCode.Archer && slot == EquipmentSlotCode.Shield
                ? (object)DBNull.Value
                : itemIdByCode[equippable.Single(item => item.Slot == (byte)slot && item.ImageNumber == fields.ClassCode + 1).Code]))
            .ToList();
        await InsertCharacterEquipmentAsync(connection, transaction, id, equipmentRows, token);
    }

    private Task<int> InsertCharacterLookAsync(DbConnection connection, DbTransaction transaction, long id, CharacterCreateData fields,
        CancellationToken token)
        => ExecuteAsync(connection, transaction,
            "INSERT INTO CharacterLook (CharacterId, Dress, Pants, Eye, HairStyle, Mustache, Cloak, Helmet, Armor)"
            + " VALUES (@id,@dress,@pants,@eye,@hair,@mustache,@cloak,@helmet,@armor)",
            token,
            ("@id", id), ("@dress", fields.Dress), ("@pants", fields.Pants), ("@eye", fields.Eye), ("@hair", fields.HairStyle),
            ("@mustache", fields.Mustache), ("@cloak", fields.Cloak), ("@helmet", fields.Helmet), ("@armor", fields.Armor));

    private async Task<Basic> BasicAsync(CancellationToken token)
    {
        await using var c = await connections.OpenReadAsync("Master", token);
        await using var cmd = Command(c, null, "SELECT Exp,Level,Hp,Mp,LocationX,LocationY,Gold FROM CharacterInfo WHERE Code=0");
        await using var r = await cmd.ExecuteReaderAsync(token);
        if (!await r.ReadAsync(token))
        {
            throw new InvalidOperationException();
        }

        return new Basic(r.GetInt32(0), r.GetInt32(1), r.GetInt32(2), r.GetInt32(3), r.GetInt32(4), r.GetInt32(5), r.GetInt64(6));
    }

    private async Task<long> InsertCharacterAsync(DbConnection c, DbTransaction t, long account, CharacterCreateData character, Basic b,
        CancellationToken token)
    {
        var sql = "INSERT INTO Character (AccountId,Nickname,BodyType,ClassCode,Exp,Level,Hp,Mp,LocationX,LocationY,Gold)"
            + " VALUES (@account,@name,@body,@class,@exp,@level,@hp,@mp,@x,@y,@gold)"
            + (dialect.Provider == DatabaseProvider.PostgreSql ? " RETURNING CharacterId" : "");
        await using var cmd = Command(c, t, sql);
        Add(cmd, "@account", account);
        Add(cmd, "@name", character.Nickname.Trim());
        Add(cmd, "@body", character.BodyType);
        Add(cmd, "@class", character.ClassCode);
        Add(cmd, "@exp", b.Exp);
        Add(cmd, "@level", b.Level);
        Add(cmd, "@hp", b.Hp);
        Add(cmd, "@mp", b.Mp);
        Add(cmd, "@x", b.X);
        Add(cmd, "@y", b.Y);
        Add(cmd, "@gold", b.Gold);

        if (dialect.Provider == DatabaseProvider.PostgreSql)
        {
            return Convert.ToInt64(await cmd.ExecuteScalarAsync(token));
        }

        await cmd.ExecuteNonQueryAsync(token);
        await using var id = Command(c, t,
            dialect.Provider == DatabaseProvider.Sqlite ? "SELECT last_insert_rowid()" : "SELECT LAST_INSERT_ID()");
        return Convert.ToInt64(await id.ExecuteScalarAsync(token));
    }

    /// <summary>
    /// 아이템 여러 줄을 INSERT 한 번으로 넣는다. 세 provider 모두 같은 여러 줄 VALUES 문법을 받는다.
    /// 생성된 키는 여기서 받지 않는다 — 줄마다 키를 되묻는 것이 예전 왕복 폭증의 원인이었고,
    /// 필요한 곳은 <see cref="CharacterItemIdsByCodeAsync"/>로 한 번에 되읽는다.
    /// </summary>
    private async Task<int> InsertCharacterItemsAsync(DbConnection c, DbTransaction t, long characterId, IReadOnlyList<int> codes,
        CancellationToken token)
    {
        var first = await ItemIdSequence.ReserveAsync(c, t, dialect, options.WorldId, codes.Count, token);
        var values = string.Join(",", codes.Select((_, index) => $"(@item{index},@id,@code{index})"));
        var parameters = new List<(string, object)> { ("@id", characterId) };
        parameters.AddRange(codes.Select((code, index) => ($"@code{index}", (object)code)));
        parameters.AddRange(codes.Select((_, index) => ($"@item{index}", (object)(first + index))));
        return await ExecuteAsync(c, t, $"INSERT INTO CharacterItem (CharacterItemId,CharacterId,Code) VALUES {values}", token, [.. parameters]);
    }

    /// <summary>방금 넣은 아이템의 Code를 CharacterItemId로 되돌린다. 코드 값은 기획 자료라 문자열로 이어 붙여도 안전하다.</summary>
    private async Task<Dictionary<int, long>> CharacterItemIdsByCodeAsync(DbConnection c, DbTransaction t, long characterId,
        IReadOnlyList<int> codes, CancellationToken token)
    {
        var filter = string.Join(",", codes.Select(code => code.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        await using var cmd = Command(c, t, $"SELECT CharacterItemId,Code FROM CharacterItem WHERE CharacterId=@id AND Code IN ({filter})");
        Add(cmd, "@id", characterId);

        await using var reader = await cmd.ExecuteReaderAsync(token);
        var map = new Dictionary<int, long>();
        while (await reader.ReadAsync(token))
        {
            map[Convert.ToInt32(reader.GetValue(1))] = reader.GetInt64(0);
        }

        return map;
    }

    private Task<int> InsertCharacterEquipmentAsync(DbConnection c, DbTransaction t, long characterId,
        IReadOnlyList<(byte Slot, object ItemId)> rows, CancellationToken token)
    {
        var values = string.Join(",", rows.Select((_, index) => $"(@id,@slot{index},@item{index},0)"));
        var parameters = new List<(string, object)> { ("@id", characterId) };
        for (var index = 0; index < rows.Count; index++)
        {
            parameters.Add(($"@slot{index}", rows[index].Slot));
            parameters.Add(($"@item{index}", rows[index].ItemId));
        }

        return ExecuteAsync(c, t, $"INSERT INTO CharacterEquipment (CharacterId, Slot, CharacterItemId, Version) VALUES {values}",
            token, [.. parameters]);
    }

    private Task<int> InsertCharacterSkillsAsync(DbConnection c, DbTransaction t, long characterId, IReadOnlyList<int> skillIds,
        CancellationToken token)
    {
        if (skillIds.Count == 0)
        {
            return Task.FromResult(0);
        }

        var values = string.Join(",", skillIds.Select((_, index) => $"(@id,@skill{index},1,@now)"));
        var parameters = new List<(string, object)> { ("@id", characterId), ("@now", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()) };
        parameters.AddRange(skillIds.Select((skillId, index) => ($"@skill{index}", (object)skillId)));
        return ExecuteAsync(c, t, $"INSERT INTO CharacterSkill (CharacterId, SkillId, SkillLevel, LearnedAtUnixMs) VALUES {values}",
            token, [.. parameters]);
    }

    /// <summary>이 직업이 시작 레벨에서 바로 쓸 수 있는 스킬. 스킬 정의의 원본은 Master DB다.</summary>
    private async Task<List<int>> StartingSkillsAsync(byte classCode, int level, CancellationToken token)
    {
        await using var connection = await connections.OpenReadAsync("Master", token);
        await using var command = Command(connection, null,
            "SELECT SkillId FROM Skill WHERE Enabled=1 AND RequiredLevel<=@level AND (ClassCode=@class OR ClassCode=255) ORDER BY SkillId");
        Add(command, "@level", level);
        Add(command, "@class", (int)classCode);

        await using var reader = await command.ExecuteReaderAsync(token);
        var skills = new List<int>();
        while (await reader.ReadAsync(token))
        {
            skills.Add(Convert.ToInt32(reader.GetValue(0)));
        }

        return skills;
    }

    private static bool SameLook(CharacterDefaultsData d, CharacterCreateData c)
        => d.Eye == c.Eye && d.Armor == c.Armor && d.Helmet == c.Helmet && d.HairStyles.Any(hair => hair.Code == c.HairStyle)
            && d.Cloak == c.Cloak && d.Dress == c.Dress && d.Pants == c.Pants && d.Mustache == c.Mustache;

    private sealed record Basic(int Exp, int Level, int Hp, int Mp, int X, int Y, long Gold);
}
