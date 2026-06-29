using Microsoft.Xna.Framework;

namespace TestClient.Model;

/// <summary>맵에 배치하는 개별 개체의 종류(나무·바위·동굴 입구 등).</summary>
public enum ObjectType
{
    Tree,         // 나무
    Rock,         // 바위
    CaveEntrance, // 동굴 입구
}

/// <summary>
/// 오브젝트 종류별 정의: 시각적 풋프린트 크기와 콜리전 영역.
/// 콜리전은 풋프린트 좌상단(0,0)을 기준으로 한 상대 타일 사각형이며,
/// 시각 크기와 다를 수 있다(예: 나무는 잎이 크지만 밑동만 막힌다).
/// </summary>
public readonly struct ObjectDef
{
    public readonly int Width;        // 풋프린트 가로(타일)
    public readonly int Height;       // 풋프린트 세로(타일)
    public readonly Rectangle Collision; // 막히는 상대 타일 영역

    public ObjectDef(int width, int height, Rectangle collision)
    {
        Width = width;
        Height = height;
        Collision = collision;
    }
}

/// <summary>오브젝트 종류별 정의를 제공한다.</summary>
public static class ObjectCatalog
{
    public static ObjectDef Of(ObjectType type) => type switch
    {
        // 나무: 2x3 풋프린트 중 맨 아랫줄(밑동)만 막힌다.
        ObjectType.Tree => new ObjectDef(2, 3, new Rectangle(0, 2, 2, 1)),
        // 바위: 1x1 전체가 막힌다.
        ObjectType.Rock => new ObjectDef(1, 1, new Rectangle(0, 0, 1, 1)),
        // 동굴 입구: 2x2 중 윗줄(절벽면)만 막히고 아랫줄(입구)은 통과할 수 있다.
        ObjectType.CaveEntrance => new ObjectDef(2, 2, new Rectangle(0, 0, 2, 1)),
        _ => new ObjectDef(1, 1, new Rectangle(0, 0, 1, 1)),
    };
}

/// <summary>맵에 배치된 오브젝트 한 개. 위치는 풋프린트 좌상단 타일 좌표.</summary>
public sealed class MapObject
{
    public ObjectType Type { get; }
    public int TileX { get; }
    public int TileY { get; }

    public MapObject(ObjectType type, int tileX, int tileY)
    {
        Type = type;
        TileX = tileX;
        TileY = tileY;
    }
}
