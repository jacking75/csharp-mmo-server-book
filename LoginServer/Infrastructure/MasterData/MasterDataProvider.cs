using System;
using System.Collections.Generic;
using System.Linq;
using LoginServer.Application;
using LoginServer.Application.Ports;
using LoginServer.Domain;
using Microsoft.Extensions.Logging;
using SqlKata.Execution;
using SharedPersistence;

namespace LoginServer.Infrastructure.MasterData;

// MasterDB의 정적 기준 데이터를 시작 시 1회 적재하여 메모리에 보관한다.
public partial class MasterDataProvider : IMasterDataProvider
{
    private readonly Dictionary<Int32, MasterBasicLookData> _basicLookDataDic = new();
    private readonly Dictionary<Int32, MasterCharacterInfo> _characterDataDic = new();
    private readonly Dictionary<Int32, MasterItemData> _itemDataDic = new();
    private readonly Dictionary<Int32, MasterItemTypeData> _itemTypeDic = new();
    private readonly Dictionary<Int32, MasterLevel> _levelDataDic = new();
    private readonly Dictionary<Int32, MasterWorldData> _worldDataDic = new();
    private readonly IRelationalConnectionFactory _connections;
    private readonly ILogger<MasterDataProvider> _logger;

    public MasterDataProvider(IRelationalConnectionFactory connections, ILogger<MasterDataProvider> logger)
    {
        _connections = connections;
        _logger = logger;
    }

    public void Init()
    {
        try
        {
            using var connection = _connections.OpenReadAsync("Master").GetAwaiter().GetResult();
            using var db = _connections.CreateQueryFactory(connection);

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
            throw;
        }
    }

    public MasterWorldData GetWorldInfo(Int32 worldId)
    {
        return _worldDataDic[worldId];
    }

    public bool TryGetWorldInfo(Int32 worldId, out MasterWorldData world)
    {
        return _worldDataDic.TryGetValue(worldId, out world);
    }

    public IReadOnlyCollection<MasterWorldData> GetWorlds()
    {
        return _worldDataDic.Values;
    }

    public MasterCharacterInfo GetCharacterData(Int32 code)
    {
        return _characterDataDic[code];
    }
}
