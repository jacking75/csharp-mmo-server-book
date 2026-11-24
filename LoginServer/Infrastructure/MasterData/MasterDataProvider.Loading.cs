using System;
using LoginServer.Domain;
using SqlKata.Execution;

namespace LoginServer.Infrastructure.MasterData;

// Master DB 표를 읽어 메모리 사전에 채운다.
public partial class MasterDataProvider
{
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
            .Select("WorldId", "WorldName", "GateWayIp", "GateWayPort")
            .Get<MasterWorldData>();

        foreach (var world in rows)
        {
            _worldDataDic.TryAdd(world.WorldId, world);
        }
    }
}
