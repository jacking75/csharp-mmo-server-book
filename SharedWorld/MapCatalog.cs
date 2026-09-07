namespace SharedWorld;

public sealed record PortalDefinition(float X, float Y, float Width, float Height, int TargetMapId, float TargetX, float TargetY);
public sealed record MapDefinition(int MapId, string Name, int Width, int Height, int TileSize, float SpawnX, float SpawnY, IReadOnlySet<(int X, int Y)> BlockedTiles, IReadOnlyList<PortalDefinition> Portals);

public static class MapCatalog
{
    public const int MapDataVersion = 1;
    private static readonly IReadOnlyDictionary<int, MapDefinition> Maps = new Dictionary<int, MapDefinition>
    {
        [1] = new(1, "Village", 40, 24, 64, 1312, 896, BuildMapOneBlockedTiles(), [new(2176, 1280, 64, 64, 2, 640, 512)]),
        [2] = new(2, "Training", 20, 16, 64, 640, 512, new HashSet<(int, int)>(), [new(64, 64, 64, 64, 1, 2112, 1216)]),
    };

    public static bool TryGet(int mapId, out MapDefinition map) => Maps.TryGetValue(mapId, out map!);
    public static bool IsWalkable(int mapId, float x, float y)
    {
        if (!TryGet(mapId, out var map) || !float.IsFinite(x) || !float.IsFinite(y)) return false;
        var tileX = (int)MathF.Floor(x / map.TileSize);
        var tileY = (int)MathF.Floor(y / map.TileSize);
        return tileX >= 0 && tileX < map.Width && tileY >= 0 && tileY < map.Height && !map.BlockedTiles.Contains((tileX, tileY));
    }
    public static bool TryGetPortal(int mapId, float x, float y, out PortalDefinition portal)
    {
        portal = default!;
        return TryGet(mapId, out var map) && (portal = map.Portals.FirstOrDefault(item => x >= item.X && x < item.X + item.Width && y >= item.Y && y < item.Y + item.Height)!) is not null;
    }


    private static IReadOnlySet<(int X, int Y)> BuildMapOneBlockedTiles()
    {
        var blocked = new HashSet<(int, int)>();
        for (var x = 0; x < 40; x++) { blocked.Add((x, 0)); blocked.Add((x, 23)); }
        for (var y = 0; y < 24; y++) { blocked.Add((0, y)); blocked.Add((39, y)); }
        for (var y = 4; y <= 8; y++) for (var x = 5; x <= 11; x++) blocked.Add((x, y));
        foreach (var point in new[] { (8, 14), (12, 16), (33, 7), (3, 18), (25, 16), (27, 10), (15, 6) }) blocked.Add(point);
        return blocked;
    }
}
