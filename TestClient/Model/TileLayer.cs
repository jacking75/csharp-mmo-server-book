namespace TestClient.Model;

/// <summary>
/// 격자 한 장. 타일을 1차원 배열에 행 우선(row-major)으로 담는다.
/// 바닥/지형지물 등 모든 레이어가 이 단위를 공유한다.
/// </summary>
public sealed class TileLayer
{
    private readonly TileType[] _tiles;

    public int Width { get; }
    public int Height { get; }

    public TileLayer(int width, int height)
    {
        Width = width;
        Height = height;
        _tiles = new TileType[width * height]; // 기본값 None
    }

    /// <summary>좌표가 격자 범위 안에 있는지.</summary>
    public bool InBounds(int x, int y) => x >= 0 && x < Width && y >= 0 && y < Height;

    /// <summary>(x, y)의 타일. 범위 밖이면 None을 돌려준다.</summary>
    public TileType Get(int x, int y) => InBounds(x, y) ? _tiles[y * Width + x] : TileType.None;

    /// <summary>(x, y)에 타일을 놓는다. 범위 밖이면 무시한다.</summary>
    public void Set(int x, int y, TileType type)
    {
        if (InBounds(x, y))
            _tiles[y * Width + x] = type;
    }

    /// <summary>모든 칸을 한 종류로 채운다.</summary>
    public void Fill(TileType type)
    {
        for (int i = 0; i < _tiles.Length; i++)
            _tiles[i] = type;
    }
}
