namespace SharedWorld;

/// <summary>맵에 배치하는 개별 개체의 종류.</summary>
public enum MapObjectType : byte
{
    Tree,         // 활엽수
    PineTree,     // 전나무
    Bush,         // 덤불
    Flower,       // 꽃
    Crop,         // 밭 작물
    Rock,         // 바위
    Stump,        // 그루터기
    House,        // 집
    Hut,          // 오두막
    Well,         // 우물
    Fence,        // 울타리
    Lamp,         // 가로등
    Signpost,     // 이정표
    Campfire,     // 모닥불
    Crate,        // 나무 상자
    CaveEntrance, // 동굴 입구
    Inn,
    Shop,
    Blacksmith,
    Church,
    Tower,
    CastleWall,
    CastleGate,
    Statue,
    RuinedColumn,
    Torch,
    Skull,
    TreasureChest,
    Stalagmite,
}

/// <summary>
/// 오브젝트 종류별 정의. 풋프린트는 시각 크기(타일)이고 콜리전은 풋프린트 좌상단을 기준으로 한
/// 상대 타일 사각형이다. 콜리전 폭이나 높이가 0이면 이동을 막지 않는다(꽃·작물).
/// </summary>
public readonly record struct MapObjectDefinition(
    int Width,
    int Height,
    int CollisionX,
    int CollisionY,
    int CollisionWidth,
    int CollisionHeight);

/// <summary>맵에 배치된 오브젝트 한 개. 위치는 풋프린트 좌상단 타일 좌표다.</summary>
public readonly record struct MapObjectPlacement(MapObjectType Type, int TileX, int TileY);

public static class MapObjectCatalog
{
    public static MapObjectDefinition Of(MapObjectType type) => type switch
    {
        // 나무: 잎이 크지만 밑동 한 줄만 막는다.
        MapObjectType.Tree => new(2, 3, 0, 2, 2, 1),
        MapObjectType.PineTree => new(2, 4, 0, 3, 2, 1),
        MapObjectType.Bush => new(1, 1, 0, 0, 1, 1),
        MapObjectType.Flower => new(1, 1, 0, 0, 0, 0),
        MapObjectType.Crop => new(1, 1, 0, 0, 0, 0),
        MapObjectType.Rock => new(1, 1, 0, 0, 1, 1),
        MapObjectType.Stump => new(1, 1, 0, 0, 1, 1),
        // 집·오두막: 지붕 윗줄 뒤로는 지나갈 수 있고 벽이 선 줄만 막는다.
        MapObjectType.House => new(4, 4, 0, 1, 4, 3),
        MapObjectType.Hut => new(3, 3, 0, 1, 3, 2),
        MapObjectType.Well => new(2, 2, 0, 0, 2, 2),
        MapObjectType.Fence => new(1, 1, 0, 0, 1, 1),
        // 가로등·이정표: 기둥이 선 아랫칸만 막는다.
        MapObjectType.Lamp => new(1, 2, 0, 1, 1, 1),
        MapObjectType.Signpost => new(1, 2, 0, 1, 1, 1),
        MapObjectType.Campfire => new(1, 1, 0, 0, 1, 1),
        MapObjectType.Crate => new(1, 1, 0, 0, 1, 1),
        // 동굴 입구: 윗줄(절벽면)만 막고 아랫줄(입구)은 지나갈 수 있다.
        MapObjectType.CaveEntrance => new(2, 2, 0, 0, 2, 1),
        MapObjectType.Inn or MapObjectType.Shop or MapObjectType.Blacksmith => new(4, 4, 0, 1, 4, 3),
        MapObjectType.Church => new(4, 5, 0, 2, 4, 3),
        MapObjectType.Tower => new(2, 4, 0, 2, 2, 2),
        MapObjectType.CastleWall => new(2, 2, 0, 1, 2, 1),
        // 현재 그림은 닫힌 문이다. 개폐 기능이 생기기 전까지 아랫부분을 막는다.
        MapObjectType.CastleGate => new(3, 3, 0, 1, 3, 2),
        MapObjectType.Statue or MapObjectType.RuinedColumn or MapObjectType.Torch or MapObjectType.Stalagmite
            => new(1, 2, 0, 1, 1, 1),
        MapObjectType.Skull => new(1, 1, 0, 0, 0, 0),
        MapObjectType.TreasureChest => new(1, 1, 0, 0, 1, 1),
        _ => new(1, 1, 0, 0, 1, 1),
    };
}
