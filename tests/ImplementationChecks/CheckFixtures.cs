using FieldServer.World;
using SharedProtocol;

/// <summary>여러 검사가 함께 쓰는 준비물.</summary>
internal static class CheckFixtures
{
    /// <summary>검증용 키 꾸러미. 부르는 쪽마다 서로 다른 키를 준다.</summary>
    public static InternalKeyRing TestKeyRing(params string[] callers)
        => InternalKeyRing.FromPairs(callers.Select(caller => new KeyValuePair<string, string>(caller, $"key-{caller}")));

    // FieldWorld는 능력치·NPC 종류 표를 함께 받는다. 표를 주지 않으면 내장 기본값으로 동작한다.
    public static FieldWorld NewWorld(TimeProvider time, CombatCatalogData? catalog = null)
    {
        var stats = new StatCatalog();
        var npcTypes = new NpcTypeCatalog();
        if (catalog is not null)
        {
            stats.Load(catalog.ClassStats, catalog.LevelExps);
            npcTypes.Load(catalog.NpcTypes, catalog.Drops);
        }

        return new FieldWorld(stats, npcTypes, time);
    }
}
