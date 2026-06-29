using System;
using System.Collections.Generic;
using LoginServer.Application;
using LoginServer.Application.Ports;
using LoginServer.Domain;
using Microsoft.Extensions.Logging;
using MySqlConnector;
using SqlKata.Compilers;
using SqlKata.Execution;

namespace LoginServer.Infrastructure.MasterData;

// MasterDB의 정적 기준 데이터를 시작 시 1회 적재하여 메모리에 보관한다.
public class MasterDataProvider : IMasterDataProvider
{
    private readonly Dictionary<Int32, MasterBasicLookData> _basicLookDataDic = new();
    private readonly Dictionary<Int32, MasterCharacterInfo> _characterDataDic = new();
    private readonly Dictionary<Int32, MasterItemData> _itemDataDic = new();
    private readonly Dictionary<Int32, MasterItemTypeData> _itemTypeDic = new();
    private readonly Dictionary<Int32, MasterLevel> _levelDataDic = new();
    private readonly Dictionary<Int32, MasterWorldData> _worldDataDic = new();
    private readonly Compiler _compiler = new MySqlCompiler();
    private readonly ILogger<MasterDataProvider> _logger;

    public MasterDataProvider(ILogger<MasterDataProvider> logger)
    {
        _logger = logger;
    }

    public void Init(String connectionString)
    {
        try
        {
            using var db = new QueryFactory(new MySqlConnection(connectionString), _compiler);

            LoadItemData(db);
            LoadItemTypeData(db);
            LoadWorldData(db);
            LoadLevelData(db);
            LoadBasicLookData(db);
            LoadCharacterData(db);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[MasterDataProvider.Init] failed");
        }
    }

    public MasterWorldData GetWorldInfo(Int32 worldId)
    {
        return _worldDataDic[worldId];
    }

    public IReadOnlyCollection<MasterWorldData> GetWorlds()
    {
        return _worldDataDic.Values;
    }

    public MasterCharacterInfo GetCharacterData(Int32 code)
    {
        return _characterDataDic[code];
    }

    public ErrorCode ValidateCharacterLook(CreateCharacterInfo character)
    {
        if (GetBasicLookType(character.Armor) != (Int32)WeaponItemType.Armor)
        {
            return LookMismatch(ErrorCode.CharacterArmorTypeMisMatch);
        }

        if (GetBasicLookType(character.Helmet) != (Int32)WeaponItemType.Helmet)
        {
            return LookMismatch(ErrorCode.CharacterHelmetTypeMisMatch);
        }

        if (GetBasicLookType(character.HairStyle) != (Int32)LookItemType.HairStyle)
        {
            return LookMismatch(ErrorCode.CharacterHairCodeMisMatch);
        }

        if (GetBasicLookType(character.Cloak) != (Int32)LookItemType.Cloak)
        {
            return LookMismatch(ErrorCode.CharacterCloakCodeMisMatch);
        }

        if (GetBasicLookType(character.Dress) != (Int32)LookItemType.Dress)
        {
            return LookMismatch(ErrorCode.CharacterDressCodeMisMatch);
        }

        if (GetBasicLookType(character.Pants) != (Int32)LookItemType.Pants)
        {
            return LookMismatch(ErrorCode.CharacterPantsCodeMisMatch);
        }

        if (GetBasicLookType(character.Mustache) != (Int32)LookItemType.Mustache)
        {
            return LookMismatch(ErrorCode.CharacterMustacheCodeMisMatch);
        }

        return ErrorCode.None;
    }

    private ErrorCode LookMismatch(ErrorCode errorCode)
    {
        _logger.LogError("[MasterDataProvider.ValidateCharacterLook] ErrorCode: {ErrorCode}", errorCode);
        return errorCode;
    }

    private Int32 GetBasicLookType(Int32 code)
    {
        return _basicLookDataDic.TryGetValue(code, out var look) ? look.Type : 0;
    }

    private void LoadCharacterData(QueryFactory db)
    {
        var rows = db.Query("CharacterInfo")
            .Select("Code", "Exp", "Level", "Hp", "Mp", "LocationX", "LocationY", "Gold")
            .Get<MasterCharacterInfo>();
        foreach (var row in rows)
        {
            _characterDataDic.TryAdd(row.Code, row);
        }
    }

    private void LoadBasicLookData(QueryFactory db)
    {
        var rows = db.Query("CharacterBasicLook").Select("Code", "Type", "Name").Get<MasterBasicLookData>();
        foreach (var row in rows)
        {
            _basicLookDataDic.TryAdd(row.Code, row);
        }
    }

    private void LoadLevelData(QueryFactory db)
    {
        var rows = db.Query("Level")
            .Select("Code", "Level", "Attack", "Defence", "Hp", "Mp", "NeedExp")
            .Get<MasterLevel>();
        foreach (var row in rows)
        {
            _levelDataDic.TryAdd(row.Code, row);
        }
    }

    private void LoadItemData(QueryFactory db)
    {
        var rows = db.Query("Item")
            .Select("Code", "Type", "Name", "Hp", "Mp", "LimitLevel", "Attack", "Defence", "ImageNumber")
            .Get<MasterItemData>();
        foreach (var row in rows)
        {
            _itemDataDic.TryAdd(row.Code, row);
        }
    }

    private void LoadItemTypeData(QueryFactory db)
    {
        var rows = db.Query("ItemType").Select("Type", "Name").Get<MasterItemTypeData>();
        foreach (var row in rows)
        {
            _itemTypeDic.TryAdd(row.Code, row);
        }
    }

    private void LoadWorldData(QueryFactory db)
    {
        var rows = db.Query("World")
            .Select("WorldId", "WorldName", "DbAddress", "DbUserId", "DbPort", "DbPassword", "DbName", "GateWayIp",
                "GateWayPort")
            .Get<MasterWorldData>();
        foreach (var world in rows)
        {
            world.ConnectionString =
                $"Server={world.DbAddress};User={world.DbUserId};port={world.DbPort};" +
                $"Password={world.DbPassword};Database={world.DbName};";
            _worldDataDic.TryAdd(world.WorldId, world);
        }
    }
}
