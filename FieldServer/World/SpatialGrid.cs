namespace FieldServer.World;

/// <summary>
/// 맵을 같은 크기의 정사각형 섹터로 나눠 엔티티를 담아 두는 공간 인덱스다.
///
/// 이것이 있기 전에는 "누가 보이는가"를 알려면 맵의 모든 엔티티를 훑어야 했다. 여기서는
/// 내 섹터와 그 이웃 몇 개만 보면 되므로, 후보 수가 맵 인원이 아니라 주변 밀도에 비례한다.
///
/// 엔티티 → 섹터 역방향 조회를 함께 들고 있다. 그래야 섹터를 옮길 때 격자 전체를 뒤지지 않고
/// 이전 섹터에서 빼고 새 섹터에 넣는 것으로 끝난다. 같은 섹터 안의 이동은 아무 일도 하지 않는다.
///
/// 이 자료는 Field 로직 스레드에서만 만진다. 잠금이 없는 이유다.
/// </summary>
public sealed class SpatialGrid(int sectorSize)
{
    private readonly int _sectorSize = sectorSize > 0 ? sectorSize : 512;
    private readonly Dictionary<Cell, HashSet<long>> _cells = [];
    private readonly Dictionary<long, Cell> _placement = [];

    private readonly record struct Cell(int MapId, int X, int Y);

    public int SectorSize => _sectorSize;

    /// <summary>엔티티의 현재 위치를 반영한다. 섹터가 그대로면 아무것도 하지 않는다.</summary>
    public void Place(long entityId, int mapId, float x, float y)
    {
        var cell = CellOf(mapId, x, y);
        if (_placement.TryGetValue(entityId, out var current))
        {
            if (current == cell)
            {
                return;
            }

            RemoveFrom(current, entityId);
        }

        _placement[entityId] = cell;
        if (!_cells.TryGetValue(cell, out var occupants))
        {
            _cells[cell] = occupants = [];
        }

        occupants.Add(entityId);
    }

    public void Remove(long entityId)
    {
        if (_placement.Remove(entityId, out var cell))
        {
            RemoveFrom(cell, entityId);
        }
    }

    public void Clear()
    {
        _cells.Clear();
        _placement.Clear();
    }

    /// <summary>
    /// (<paramref name="mapId"/>, <paramref name="x"/>, <paramref name="y"/>)가 속한 섹터와
    /// 그 둘레 <paramref name="radius"/>칸 안의 엔티티를 모은다. 다른 맵의 엔티티는 애초에 다른 섹터라 섞이지 않는다.
    /// </summary>
    public void CollectNear(int mapId, float x, float y, int radius, HashSet<long> into)
    {
        var center = CellOf(mapId, x, y);
        for (var dy = -radius; dy <= radius; dy++)
        {
            for (var dx = -radius; dx <= radius; dx++)
            {
                if (_cells.TryGetValue(new Cell(mapId, center.X + dx, center.Y + dy), out var occupants))
                {
                    into.UnionWith(occupants);
                }
            }
        }
    }

    private void RemoveFrom(Cell cell, long entityId)
    {
        if (!_cells.TryGetValue(cell, out var occupants))
        {
            return;
        }

        occupants.Remove(entityId);

        // 빈 섹터를 남겨 두면 넓은 맵을 한 번 훑고 지나간 뒤 격자가 영원히 커진 채로 남는다.
        if (occupants.Count == 0)
        {
            _cells.Remove(cell);
        }
    }

    private Cell CellOf(int mapId, float x, float y)
        => new(mapId, (int)MathF.Floor(x / _sectorSize), (int)MathF.Floor(y / _sectorSize));
}
