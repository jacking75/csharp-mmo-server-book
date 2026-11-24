namespace SharedWorld;

/// <summary>
/// 맵 한 장을 지형 칠하기와 오브젝트 배치로 조립한다.
/// <see cref="Build"/>에서 지형과 오브젝트 콜리전을 한 번 구워 <see cref="MapDefinition"/>을 만든다.
/// </summary>
public sealed class MapBuilder
{
    private readonly TileType[] _tiles;
    private readonly bool[] _objectBlocked;
    private readonly List<MapObjectPlacement> _objects = [];

    public int Width { get; }
    public int Height { get; }

    public MapBuilder(int width, int height, TileType fill)
    {
        Width = width;
        Height = height;
        _tiles = new TileType[width * height];
        _objectBlocked = new bool[width * height];
        Array.Fill(_tiles, fill);
    }

    /// <summary>(tileX, tileY)의 바닥 타일. 맵 밖은 절벽으로 본다.</summary>
    public TileType TileAt(int tileX, int tileY)
        => InBounds(tileX, tileY) ? _tiles[tileY * Width + tileX] : TileType.Cliff;

    /// <summary>(x0, y0)~(x1, y1) 사각형을 경계까지 포함해 채운다. 맵 밖은 잘라낸다.</summary>
    public void FillArea(int x0, int y0, int x1, int y1, TileType tile)
    {
        for (var y = Math.Max(0, y0); y <= Math.Min(Height - 1, y1); y++)
        {
            for (var x = Math.Max(0, x0); x <= Math.Min(Width - 1, x1); x++)
            {
                _tiles[y * Width + x] = tile;
            }
        }
    }

    /// <summary>(x0, y0)~(x1, y1) 사각형의 테두리만 채운다.</summary>
    public void OutlineArea(int x0, int y0, int x1, int y1, TileType tile)
    {
        FillArea(x0, y0, x1, y0, tile);
        FillArea(x0, y1, x1, y1, tile);
        FillArea(x0, y0, x0, y1, tile);
        FillArea(x1, y0, x1, y1, tile);
    }

    /// <summary>오브젝트를 (tileX, tileY) 풋프린트 좌상단에 배치하고 콜리전을 굽는다.</summary>
    public void Place(MapObjectType type, int tileX, int tileY)
    {
        _objects.Add(new MapObjectPlacement(type, tileX, tileY));

        var definition = MapObjectCatalog.Of(type);
        for (var dy = 0; dy < definition.CollisionHeight; dy++)
        {
            for (var dx = 0; dx < definition.CollisionWidth; dx++)
            {
                var blockedX = tileX + definition.CollisionX + dx;
                var blockedY = tileY + definition.CollisionY + dy;
                if (InBounds(blockedX, blockedY))
                {
                    _objectBlocked[blockedY * Width + blockedX] = true;
                }
            }
        }
    }

    /// <summary>
    /// 풋프린트가 통째로 빈 잔디일 때만 배치한다. 길·광장·물·밭과 이미 놓인 오브젝트는 건너뛰므로
    /// 흩뿌리기가 Spawn 지점이나 포털로 가는 길을 막지 않는다.
    /// </summary>
    public bool TryPlace(MapObjectType type, int tileX, int tileY)
    {
        var definition = MapObjectCatalog.Of(type);
        for (var dy = 0; dy < definition.Height; dy++)
        {
            for (var dx = 0; dx < definition.Width; dx++)
            {
                // 맵 밖은 TileAt이 절벽을 돌려주므로 함께 걸러진다.
                if (TileAt(tileX + dx, tileY + dy) != TileType.Grass)
                {
                    return false;
                }

                if (_objectBlocked[(tileY + dy) * Width + tileX + dx])
                {
                    return false;
                }
            }
        }

        Place(type, tileX, tileY);
        return true;
    }

    /// <summary>사각형 안의 빈 잔디에 지정한 비율만큼 오브젝트를 흩뿌린다. 같은 seed면 항상 같은 배치다.</summary>
    public void Scatter(MapObjectType type, int x0, int y0, int x1, int y1, int percent, int seed)
    {
        for (var y = y0; y <= y1; y++)
        {
            for (var x = x0; x <= x1; x++)
            {
                if (Hash(x, y, seed) % 100 < percent)
                {
                    TryPlace(type, x, y);
                }
            }
        }
    }

    public MapDefinition Build(
        int mapId,
        string name,
        int tileSize,
        float spawnX,
        float spawnY,
        bool instanced,
        params PortalDefinition[] portals)
    {
        var blocked = new bool[_tiles.Length];
        for (var index = 0; index < _tiles.Length; index++)
        {
            blocked[index] = _objectBlocked[index] || _tiles[index].BlocksMovement();
        }

        var objects = _objects
            .OrderBy(item => item.TileY + MapObjectCatalog.Of(item.Type).Height)
            .ThenBy(item => item.TileX)
            .ToArray();

        return new MapDefinition(mapId, name, Width, Height, tileSize, spawnX, spawnY, _tiles, blocked, objects, portals, instanced);
    }

    private bool InBounds(int tileX, int tileY) => tileX >= 0 && tileX < Width && tileY >= 0 && tileY < Height;

    // 좌표만으로 결정되는 해시다. 어느 프로세스에서 만들어도 같은 맵이 나온다.
    private static int Hash(int x, int y, int seed)
    {
        var value = (uint)(x * 73856093 ^ y * 19349663 ^ seed * 83492791);
        value ^= value >> 13;
        value *= 2246822519;
        value ^= value >> 16;

        return (int)(value & 0x7FFFFFFF);
    }
}
