namespace SharedWorld;

public sealed record PortalDefinition(float X, float Y, float Width, float Height, int TargetMapId, float TargetX, float TargetY);

/// <summary>
/// 맵 한 장의 완성된 자료다. 클라이언트·Field·NPC가 같은 자료로 통행을 판정한다.
/// <see cref="Blocked"/>는 지형과 오브젝트 콜리전을 미리 구워 둔 격자라 판정이 항상 O(1)이고,
/// <see cref="Objects"/>는 발치(풋프린트 아랫줄) 순으로 정렬돼 있어 그리는 쪽이 그대로 순회하면 된다.
/// </summary>
public sealed record MapDefinition(
    int MapId,
    string Name,
    int Width,
    int Height,
    int TileSize,
    float SpawnX,
    float SpawnY,
    TileType[] Tiles,
    bool[] Blocked,
    IReadOnlyList<MapObjectPlacement> Objects,
    IReadOnlyList<PortalDefinition> Portals,
    bool Instanced = false)
{
    public IReadOnlyList<TownService> Services { get; init; } = [];

    public int PixelWidth => Width * TileSize;
    public int PixelHeight => Height * TileSize;

    public bool InBounds(int tileX, int tileY) => tileX >= 0 && tileX < Width && tileY >= 0 && tileY < Height;

    /// <summary>(tileX, tileY)의 바닥 타일. 맵 밖은 맵을 둘러싼 절벽으로 본다.</summary>
    public TileType TileAt(int tileX, int tileY) => InBounds(tileX, tileY) ? Tiles[tileY * Width + tileX] : TileType.Cliff;

    /// <summary>(tileX, tileY) 칸에 설 수 있는지.</summary>
    public bool IsTileWalkable(int tileX, int tileY) => InBounds(tileX, tileY) && !Blocked[tileY * Width + tileX];
}
