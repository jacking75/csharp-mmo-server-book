using System.Collections.Generic;
using Microsoft.Xna.Framework;

namespace TestClient.Model;

/// <summary>
/// 바람의나라 스타일 필드 하나의 타일맵 데이터.
///   - Ground : 바닥/연속 지형(잔디·길·물·벽 등) 타일 한 장. 항상 채워진다.
///   - Objects: 나무·바위·동굴 입구 등 개별 개체. 멀티타일 풋프린트 + 분리된 콜리전 영역.
/// 통행 판정은 바닥 타일 + 오브젝트 콜리전을 종합한다. 오브젝트 콜리전은 배치 시
/// 셀 단위로 미리 구워(bake) 두므로 IsWalkable은 항상 O(1)이다.
/// </summary>
public sealed class MapData
{
    private readonly List<MapObject> _objects = new();
    private readonly bool[] _blocked; // 오브젝트 콜리전을 구워 둔 셀 격자

    public string Name { get; }
    public int Width { get; }
    public int Height { get; }

    /// <summary>타일 한 칸의 픽셀 크기(정사각형).</summary>
    public int TileSize { get; }

    public TileLayer Ground { get; }
    public IReadOnlyList<MapObject> Objects => _objects;

    public MapData(string name, int width, int height, int tileSize)
    {
        Name = name;
        Width = width;
        Height = height;
        TileSize = tileSize;
        Ground = new TileLayer(width, height);
        _blocked = new bool[width * height];
    }

    /// <summary>오브젝트를 (tileX, tileY) 풋프린트 좌상단에 배치하고 콜리전을 굽는다.</summary>
    public void Place(ObjectType type, int tileX, int tileY)
    {
        _objects.Add(new MapObject(type, tileX, tileY));

        Rectangle c = ObjectCatalog.Of(type).Collision;
        for (int dy = 0; dy < c.Height; dy++)
        {
            for (int dx = 0; dx < c.Width; dx++)
            {
                int bx = tileX + c.X + dx;
                int by = tileY + c.Y + dy;
                if (InBounds(bx, by))
                    _blocked[by * Width + bx] = true;
            }
        }
    }

    /// <summary>타일 좌표가 맵 범위 안에 있는지.</summary>
    public bool InBounds(int x, int y) => x >= 0 && x < Width && y >= 0 && y < Height;

    /// <summary>(x, y) 칸으로 이동할 수 있는지. 범위 밖이거나 바닥/오브젝트가 막으면 불가.</summary>
    public bool IsWalkable(int x, int y)
    {
        if (!InBounds(x, y))
            return false;

        return !_blocked[y * Width + x]
            && !Ground.Get(x, y).BlocksMovement();
    }
}
