using Microsoft.Xna.Framework;
using TestClient.Model;

namespace TestClient.Rendering;

/// <summary>
/// 타일 외형을 제공한다. 지금은 플레이스홀더 단색이다.
/// 스프라이트를 도입할 때는 이 색 테이블을 텍스처 키 테이블로 바꾸고
/// <see cref="TileRenderer"/>의 DrawTile 한 곳만 수정하면 된다.
/// </summary>
public static class TilePalette
{
    public static Color ColorOf(TileType type) => type switch
    {
        // 바닥(걸을 수 있음)
        TileType.Grass => new Color(96, 150, 78),
        TileType.Dirt  => new Color(134, 104, 66),
        TileType.Road  => new Color(170, 150, 110),
        TileType.Sand  => new Color(214, 198, 138),
        TileType.Floor => new Color(150, 140, 130),

        // 지형(막힘)
        TileType.Water => new Color(70, 110, 170),
        TileType.Cliff => new Color(90, 84, 78),
        TileType.Wall  => new Color(86, 74, 66),

        _ => Color.Transparent, // None
    };
}
