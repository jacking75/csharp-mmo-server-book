namespace SharedWorld;

/// <summary>
/// Map 1 "Village". 100x64 타일(6400x4096 픽셀)의 야외 필드다.
/// 마을 광장을 가운데 두고 북서쪽 호수, 남북으로 흐르는 강, 동쪽 숲, 남쪽 밭으로 나뉘며
/// 큰길과 다리로 이어진다. 화면(1600x900)보다 훨씬 넓어 시야 밖 엔티티를 확인할 수 있다.
/// </summary>
internal static class VillageMap
{
    private const int Width = 100;
    private const int Height = 64;
    private const int TileSize = 64;

    // 큰길이 만나는 마을 광장 위. FieldServer 설정과 저장된 캐릭터 위치가 이 좌표를 쓴다.
    private const float SpawnX = 1312f;
    private const float SpawnY = 896f;

    // 동굴 입구 아래 칸(타일 34,20)을 밟으면 Map 2로 넘어간다.
    private static readonly PortalDefinition CavePortal = new(2176f, 1280f, 64f, 64f, 2, 640f, 512f);

    public static MapDefinition Build()
    {
        var map = new MapBuilder(Width, Height, TileType.Grass);
        PaintTerrain(map);
        PaintRoads(map);
        BuildVillage(map);
        BuildFarm(map);
        BuildBeach(map);
        PlantNature(map);
        return map.Build(1, "Village", TileSize, SpawnX, SpawnY, CavePortal);
    }

    private static void PaintTerrain(MapBuilder map)
    {
        // 맵 바깥 두 칸은 넘어갈 수 없는 산맥이다.
        map.FillArea(0, 0, Width - 1, 1, TileType.Cliff);
        map.FillArea(0, Height - 2, Width - 1, Height - 1, TileType.Cliff);
        map.FillArea(0, 0, 1, Height - 1, TileType.Cliff);
        map.FillArea(Width - 2, 0, Width - 1, Height - 1, TileType.Cliff);

        // 북서쪽 호수와 물가 모래밭, 그 아래 호숫가 산책로.
        map.FillArea(4, 3, 12, 9, TileType.Sand);
        map.FillArea(5, 4, 11, 8, TileType.Water);
        map.FillArea(3, 10, 13, 10, TileType.Dirt);

        // 맵을 남북으로 가르는 강. 다리 두 개로만 건널 수 있다.
        map.FillArea(53, 2, 57, Height - 3, TileType.Sand);
        map.FillArea(54, 2, 56, Height - 3, TileType.Water);

        // 북동쪽 바위 능선. 가운데 한 곳만 통로로 열려 있다.
        map.FillArea(80, 4, 96, 10, TileType.Cliff);
        map.FillArea(86, 4, 88, 10, TileType.Grass);

        // 남서쪽 바위 언덕.
        map.FillArea(3, 55, 14, 60, TileType.Cliff);
    }

    private static void PaintRoads(MapBuilder map)
    {
        map.FillArea(20, 2, 21, Height - 3, TileType.Road);   // 남북 대로
        map.FillArea(2, 13, Width - 3, 14, TileType.Road);    // 동서 대로
        map.FillArea(20, 38, 80, 39, TileType.Road);          // 남쪽 가로길
        map.FillArea(70, 14, 71, 39, TileType.Road);          // 동쪽 세로길

        // 강을 건너는 다리 두 개.
        map.FillArea(54, 13, 56, 14, TileType.Bridge);
        map.FillArea(54, 38, 56, 39, TileType.Bridge);
    }

    private static void BuildVillage(MapBuilder map)
    {
        // 광장 석재 바닥과 동굴로 이어지는 흙 공터.
        map.FillArea(16, 16, 27, 23, TileType.Floor);
        map.FillArea(32, 18, 35, 21, TileType.Dirt);
        map.FillArea(28, 20, 35, 20, TileType.Road);

        map.Place(MapObjectType.House, 13, 6);
        map.Place(MapObjectType.House, 25, 5);
        map.Place(MapObjectType.House, 28, 15);
        map.Place(MapObjectType.House, 12, 17);
        map.Place(MapObjectType.House, 29, 24);
        map.Place(MapObjectType.Hut, 17, 10);
        map.Place(MapObjectType.Hut, 24, 10);
        map.Place(MapObjectType.Hut, 33, 9);
        map.Place(MapObjectType.Hut, 8, 17);

        // 광장 살림살이.
        map.Place(MapObjectType.Well, 21, 18);
        map.Place(MapObjectType.Campfire, 25, 21);
        map.Place(MapObjectType.Crate, 17, 21);
        map.Place(MapObjectType.Crate, 17, 22);
        map.Place(MapObjectType.Crate, 26, 17);

        // 광장 네 귀퉁이와 대로변 가로등.
        foreach (var (x, y) in new[] { (16, 16), (27, 16), (16, 22), (27, 22), (19, 8), (22, 8), (19, 28), (22, 28), (19, 44), (22, 44) })
            map.Place(MapObjectType.Lamp, x, y);

        // 갈림길 이정표.
        map.Place(MapObjectType.Signpost, 22, 11);
        map.Place(MapObjectType.Signpost, 57, 11);
        map.Place(MapObjectType.Signpost, 72, 40);

        // Map 2로 가는 동굴. 아랫줄이 포털 칸이다.
        map.Place(MapObjectType.CaveEntrance, 34, 19);
    }

    private static void BuildFarm(MapBuilder map)
    {
        map.FillArea(5, 42, 17, 52, TileType.Farmland);

        // 두 줄 간격으로 심은 작물은 통행을 막지 않는다.
        for (var y = 42; y <= 52; y += 2)
            for (var x = 5; x <= 17; x++)
                map.Place(MapObjectType.Crop, x, y);

        // 밭을 둘러싼 울타리. 북쪽 한 칸만 문으로 비워 둔다.
        for (var x = 5; x <= 17; x++)
        {
            if (x != 11) map.Place(MapObjectType.Fence, x, 41);
            map.Place(MapObjectType.Fence, x, 53);
        }
        for (var y = 42; y <= 52; y++)
        {
            map.Place(MapObjectType.Fence, 4, y);
            map.Place(MapObjectType.Fence, 18, y);
        }

        map.Place(MapObjectType.Hut, 7, 38);
        map.Place(MapObjectType.Crate, 12, 39);
    }

    private static void BuildBeach(MapBuilder map)
    {
        map.FillArea(60, 52, 80, Height - 3, TileType.Sand);

        map.Place(MapObjectType.Campfire, 68, 56);
        map.Place(MapObjectType.Crate, 67, 56);
        map.Place(MapObjectType.Crate, 69, 57);
        foreach (var (x, y) in new[] { (63, 55), (66, 58), (70, 53), (75, 57), (78, 60) })
            map.Place(MapObjectType.Rock, x, y);
        map.Place(MapObjectType.Stump, 64, 57);
        map.Place(MapObjectType.Stump, 72, 59);
    }

    // 흩뿌리기는 빈 잔디에만 놓이므로 길·광장·밭과 Spawn·포털 칸은 건드리지 않는다.
    private static void PlantNature(MapBuilder map)
    {
        map.Scatter(MapObjectType.Tree, 60, 16, 96, 36, 13, seed: 11);
        map.Scatter(MapObjectType.PineTree, 62, 18, 96, 34, 8, seed: 12);
        map.Scatter(MapObjectType.Tree, 74, 42, 96, 60, 12, seed: 13);
        map.Scatter(MapObjectType.PineTree, 2, 16, 16, 34, 9, seed: 14);
        map.Scatter(MapObjectType.Tree, 24, 42, 50, 60, 9, seed: 15);
        map.Scatter(MapObjectType.Tree, 24, 2, 50, 11, 7, seed: 16);

        map.Scatter(MapObjectType.Bush, 2, 2, Width - 3, Height - 3, 4, seed: 21);
        map.Scatter(MapObjectType.Rock, 2, 2, Width - 3, Height - 3, 2, seed: 22);
        map.Scatter(MapObjectType.Flower, 2, 2, Width - 3, Height - 3, 6, seed: 23);
        map.Scatter(MapObjectType.Stump, 2, 2, Width - 3, Height - 3, 1, seed: 24);
    }
}
