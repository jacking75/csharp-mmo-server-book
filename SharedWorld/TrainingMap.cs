namespace SharedWorld;

/// <summary>
/// Map 2 "Training". 64x48 타일(4096x3072 픽셀)의 훈련장이다.
/// 돌바닥 연무장을 벽이 둘러싸고, 서쪽 진입로 끝의 동굴로 Map 1과 이어진다.
/// </summary>
internal static class TrainingMap
{
    private const int Width = 64;
    private const int Height = 48;
    private const int TileSize = 64;

    // 진입로 위. FieldServer Map 2 설정이 이 좌표를 Spawn으로 쓴다.
    private const float SpawnX = 640f;
    private const float SpawnY = 512f;

    // 동굴 입구 아래 칸(타일 14,17)을 밟으면 Map 1 동굴 앞으로 돌아간다.
    private static readonly PortalDefinition CavePortal = new(896f, 1088f, 64f, 64f, 1, 2112f, 1216f);

    public static MapDefinition Build()
    {
        var map = new MapBuilder(Width, Height, TileType.Grass);
        PaintTerrain(map);
        BuildTrainingGround(map);
        PlantNature(map);
        return map.Build(2, "Training", TileSize, SpawnX, SpawnY, CavePortal);
    }

    private static void PaintTerrain(MapBuilder map)
    {
        // 훈련장을 두 칸 두께 벽이 둘러싼다.
        map.FillArea(0, 0, Width - 1, 1, TileType.Wall);
        map.FillArea(0, Height - 2, Width - 1, Height - 1, TileType.Wall);
        map.FillArea(0, 0, 1, Height - 1, TileType.Wall);
        map.FillArea(Width - 2, 0, Width - 1, Height - 1, TileType.Wall);

        // 연무장 바닥과 가운데 모래 대련장.
        map.FillArea(20, 14, 46, 34, TileType.Floor);
        map.FillArea(26, 19, 40, 29, TileType.Sand);

        // 서쪽 산책로(NPC 순찰로)와 남북 진입로, 동굴 앞 공터, 연무장으로 가는 길.
        map.FillArea(3, 6, 14, 6, TileType.Dirt);
        map.FillArea(10, 6, 10, 20, TileType.Dirt);
        map.FillArea(13, 15, 16, 18, TileType.Dirt);
        map.FillArea(10, 20, 20, 20, TileType.Dirt);

        // 남동쪽 연못.
        map.FillArea(47, 35, 57, 43, TileType.Sand);
        map.FillArea(48, 36, 56, 42, TileType.Water);
    }

    private static void BuildTrainingGround(MapBuilder map)
    {
        // Map 1으로 돌아가는 동굴. 아랫줄이 포털 칸이다.
        map.Place(MapObjectType.CaveEntrance, 14, 16);

        // 대련장 허수아비 대용 나무 상자 두 줄.
        for (var x = 28; x <= 38; x += 3)
        {
            map.Place(MapObjectType.Crate, x, 21);
            map.Place(MapObjectType.Crate, x, 27);
        }

        // 연무장 네 귀퉁이 가로등과 한쪽 모닥불.
        foreach (var (x, y) in new[] { (20, 14), (46, 14), (20, 33), (46, 33) })
            map.Place(MapObjectType.Lamp, x, y);
        map.Place(MapObjectType.Campfire, 23, 31);
        map.Place(MapObjectType.Crate, 22, 30);
        map.Place(MapObjectType.Crate, 24, 30);

        map.Place(MapObjectType.Well, 50, 20);
        map.Place(MapObjectType.Signpost, 11, 21);

        // 동쪽 울타리 우리. 남쪽 한 칸이 문이다.
        for (var x = 50; x <= 56; x++)
        {
            map.Place(MapObjectType.Fence, x, 8);
            if (x != 53) map.Place(MapObjectType.Fence, x, 14);
        }
        for (var y = 9; y <= 13; y++)
        {
            map.Place(MapObjectType.Fence, 50, y);
            map.Place(MapObjectType.Fence, 56, y);
        }
    }

    private static void PlantNature(MapBuilder map)
    {
        map.Scatter(MapObjectType.PineTree, 2, 2, Width - 3, Height - 3, 6, seed: 31);
        map.Scatter(MapObjectType.Tree, 2, 2, Width - 3, Height - 3, 5, seed: 32);
        map.Scatter(MapObjectType.Bush, 2, 2, Width - 3, Height - 3, 4, seed: 33);
        map.Scatter(MapObjectType.Rock, 2, 2, Width - 3, Height - 3, 3, seed: 34);
        map.Scatter(MapObjectType.Flower, 2, 2, Width - 3, Height - 3, 5, seed: 35);
    }
}
