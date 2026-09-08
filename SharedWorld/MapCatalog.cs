namespace SharedWorld;

public static class MapCatalog
{
    /// <summary>맵 자료가 바뀌면 올린다. 버전이 다른 프로세스끼리는 서로 입장을 거절한다.</summary>
    public const int MapDataVersion = 2;

    private static readonly IReadOnlyDictionary<int, MapDefinition> Maps = new Dictionary<int, MapDefinition>
    {
        [1] = VillageMap.Build(),
        [2] = TrainingMap.Build(),
    };

    public static bool TryGet(int mapId, out MapDefinition map) => Maps.TryGetValue(mapId, out map!);

    public static bool IsWalkable(int mapId, float x, float y)
    {
        if (!TryGet(mapId, out var map) || !float.IsFinite(x) || !float.IsFinite(y)) return false;
        return map.IsTileWalkable((int)MathF.Floor(x / map.TileSize), (int)MathF.Floor(y / map.TileSize));
    }

    public static bool TryGetPortal(int mapId, float x, float y, out PortalDefinition portal)
    {
        portal = default!;
        return TryGet(mapId, out var map) && (portal = map.Portals.FirstOrDefault(item => x >= item.X && x < item.X + item.Width && y >= item.Y && y < item.Y + item.Height)!) is not null;
    }
}
