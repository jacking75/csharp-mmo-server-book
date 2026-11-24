using SharedWorld;
using Xunit;

namespace UnitTests;

/// <summary>Field·NPC·클라이언트가 같은 자료로 통행을 판정하므로 맵 자료 자체를 확인한다.</summary>
public class MapCatalogTests
{
    [Fact]
    public void IsWalkable_맵_경계_밖은_설_수_없다()
    {
        Assert.True(MapCatalog.TryGet(1, out var map));

        Assert.True(MapCatalog.IsWalkable(1, map.SpawnX, map.SpawnY));
        Assert.False(MapCatalog.IsWalkable(1, map.PixelWidth, map.SpawnY));
        Assert.False(MapCatalog.IsWalkable(1, map.SpawnX, map.PixelHeight));
        Assert.False(MapCatalog.IsWalkable(1, -1, map.SpawnY));
    }

    [Fact]
    public void IsWalkable_막는_지형은_거절하고_걸을_수_있는_지형은_허용한다()
    {
        Assert.True(MapCatalog.TryGet(1, out var map));

        Assert.Equal(TileType.Water, map.TileAt(55, 20));
        Assert.False(MapCatalog.IsWalkable(1, 55 * 64 + 32, 20 * 64 + 32));

        Assert.Equal(TileType.Sand, map.TileAt(53, 20));
        Assert.True(MapCatalog.IsWalkable(1, 53 * 64 + 32, 20 * 64 + 32));
    }

    [Fact]
    public void IsWalkable_같은_좌표라도_맵마다_답이_다르다()
    {
        // Map 2의 Spawn(640, 512)은 Map 1에서는 북서쪽 호수 한가운데다.
        Assert.True(MapCatalog.IsWalkable(2, 640, 512));
        Assert.False(MapCatalog.IsWalkable(1, 640, 512));

        // Map 1은 6400x4096, Map 2는 4096x3072이라 Map 1에만 있는 좌표가 있다.
        Assert.True(MapCatalog.TryGet(1, out var village));
        Assert.True(MapCatalog.TryGet(2, out var training));

        Assert.Equal(6400, village.PixelWidth);
        Assert.Equal(4096, training.PixelWidth);
    }

    [Fact]
    public void IsWalkable_없는_맵과_유한하지_않은_좌표를_거절한다()
    {
        Assert.False(MapCatalog.TryGet(99, out _));

        Assert.False(MapCatalog.IsWalkable(99, 1312, 896));
        Assert.False(MapCatalog.IsWalkable(1, float.NaN, 896));
        Assert.False(MapCatalog.IsWalkable(1, 1312, float.PositiveInfinity));
    }
}
