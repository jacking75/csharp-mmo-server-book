using SharedObservability;
using SharedProtocol;
using System.Diagnostics;

namespace FieldServer.World;

// ---- 기동 때 읽는 표 ------------------------------------------------------------------
public sealed partial class FieldRuntime
{
    /// <summary>
    /// 기동 때 읽는 표를 모두 읽었는가. 읽기가 시작되기 전(단위 테스트처럼 루프를 돌리지 않는 경우)에는 따지지 않는다.
    /// 읽기 시작 뒤에는 실패한 표가 하나라도 있으면 false이고, readiness와 입장·전이 허용이 이 값을 따른다.
    /// </summary>
    public bool CatalogsReady => !_catalogLoadStarted
        || (_skills.Loaded && _stats.Loaded && _npcTypes.Loaded && _npcSpawnsLoaded && _items.Loaded && _itemIds.Loaded);

    /// <summary>
    /// 스킬·전투 수치와 NPC 배치는 모두 DB가 원본이다. 로직 스레드가 시작할 때 DB 스레드에 읽기를 맡긴다.
    /// 읽기에 실패하면 성공할 때까지 간격을 늘리며 다시 시도한다. 기본값으로 체력 30·보상 0짜리 게임을 조용히 돌리지 않는다.
    /// 다 읽을 때까지 이 Field는 readiness가 내려가 있고(<see cref="CatalogsReady"/>) 새 입장·전이를 받지 않는다.
    /// </summary>
    private void LoadCatalogs()
    {
        _catalogLoadStarted = true;

        LoadCatalog<SkillCatalogData>("skill", done => _dbWorker.Skills(_options.WorldId, done), loaded =>
        {
            _skills.Load(loaded.Skills);
            _logger.LogInformation("Skill catalog loaded. Count={Count}", loaded.Skills.Count);
        });

        LoadCatalog<CombatCatalogData>("combat", done => _dbWorker.CombatCatalog(_options.WorldId, done), loaded =>
        {
            _stats.Load(loaded.ClassStats, loaded.LevelExps);
            _npcTypes.Load(loaded.NpcTypes, loaded.Drops);
            _logger.LogInformation("Combat catalog loaded. ClassStats={ClassStats} NpcTypes={NpcTypes} Drops={Drops}",
                loaded.ClassStats.Count, loaded.NpcTypes.Count, loaded.Drops.Count);

            // NPC 배치는 전투 수치보다 뒤에 읽어야 한다. NPC의 최대 HP가 NpcType 표에서 오기 때문이다.
            LoadNpcSpawns();
        });

        // 아이템 정의와 첫 번호 구간. 드롭·구매를 DB 응답 전에 가방에 넣으려면 둘 다 있어야 한다.
        LoadCatalog<ItemCatalogData>("item", done => _dbWorker.ItemCatalog(_options.WorldId, done), loaded =>
        {
            _items.Load(loaded);
            _logger.LogInformation("Item catalog loaded. Items={Items} InventoryCapacity={Capacity}",
                loaded.Items.Count, loaded.InventoryCapacity);
        });
        LoadCatalog<ItemIdBlockData>("item id block", done => _dbWorker.ReserveItemIds(_options.WorldId, ItemIdPool.BlockSize, done),
            block => _itemIds.Add(block));
    }

    private void LoadNpcSpawns()
        => LoadCatalog<NpcSpawnCatalogData>("npc spawn", done => _dbWorker.NpcSpawns(_options.WorldId, _options.ServedMapIds, done),
            spawns =>
            {
                _world.LoadNpcs(spawns.Npcs);
                _npcSpawnsLoaded = true;
                _logger.LogInformation("NPC spawns loaded. Count={Count} Maps={Maps}",
                    _world.NpcCount, string.Join(",", _options.ServedMapIds));
            });

    /// <summary>실패하면 1초, 2초, 4초... 최대 30초 간격으로 계속 다시 읽는다. 실패마다 지표를 올리고 오류 로그를 남긴다.</summary>
    private void LoadCatalog<TData>(string catalog, Action<Action<CharacterServiceResponse<TData>>> read, Action<TData> apply,
        int attempt = 1, double retryInSeconds = 1)
    {
        // 시도 한 번을 한 사건으로 묶는다. DB 스레드가 이 추적 문맥을 이어받아 DBWorker 호출에 싣고, 결과를 받을 때 다시 되살리므로
        // Field의 실패 로그와 DBWorker의 DB 오류 로그가 같은 상관 ID를 갖는다.
        var previous = Activity.Current;
        var activity = BackgroundActivity.Start($"catalog load {catalog}");

        read(loaded =>
        {
            if (TryApplyCatalog(catalog, loaded, apply, activity, attempt, retryInSeconds))
            {
                return;
            }

            Schedule(TimeSpan.FromSeconds(retryInSeconds),
                () => LoadCatalog(catalog, read, apply, attempt + 1, Math.Min(retryInSeconds * 2, 30)));
        });

        // 로직 스레드는 이 span 안에 머물지 않는다. 다음 일감이 이 사건에 매달리지 않게 원래대로 돌린다.
        Activity.Current = previous;
    }

    /// <summary>읽은 표를 적용했으면 true. 실패면 지표와 오류 로그를 남기고 false다. 이 시도의 추적 문맥 안에서 돈다.</summary>
    private bool TryApplyCatalog<TData>(
        string catalog, CharacterServiceResponse<TData> loaded, Action<TData> apply, Activity? activity, int attempt, double retryInSeconds)
    {
        var outer = Activity.Current;
        using (activity)
        {
            Activity.Current = activity;
            try
            {
                if (loaded.Result == 0 && loaded.Data is not null)
                {
                    apply(loaded.Data);
                    _metrics.CatalogLoaded(catalog);
                    return true;
                }

                _metrics.CatalogLoadFailed(catalog);
                _logger.LogError(
                    "Catalog load failed; retrying. Catalog={Catalog} Attempt={Attempt} Result={Result} RetryInSeconds={Seconds}",
                    catalog, attempt, loaded.Result, retryInSeconds);
                return false;
            }
            finally
            {
                Activity.Current = outer;
            }
        }
    }
}
