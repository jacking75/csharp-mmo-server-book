using Microsoft.Xna.Framework;
using SharedWorld;

namespace TestClient.Rendering;

/// <summary>
/// 바닥 타일의 색을 제공한다. 색은 여기서만 정의하고 무늬는 <see cref="TileRenderer"/>가 그린다.
/// </summary>
public static class TilePalette
{
    /// <summary>칸 전체를 채우는 바탕색.</summary>
    public static Color BaseOf(TileType tile) => tile switch
    {
        TileType.Grass => new Color(92, 146, 74),
        TileType.Dirt => new Color(136, 108, 74),
        TileType.Road => new Color(176, 158, 120),
        TileType.Sand => new Color(224, 206, 152),
        TileType.Farmland => new Color(120, 86, 56),
        TileType.Floor => new Color(154, 150, 144),
        TileType.Bridge => new Color(150, 110, 68),
        TileType.Water => new Color(56, 102, 164),
        TileType.Cliff => new Color(108, 102, 96),
        TileType.Wall => new Color(124, 108, 92),
        TileType.Cave => new Color(76, 78, 83),
        TileType.Lava => new Color(199, 73, 40),
        TileType.Snow => new Color(220, 235, 237),
        TileType.Swamp => new Color(77, 101, 65),
        _ => Color.Magenta,
    };

    /// <summary>바탕 위에 얹는 어두운 무늬색(풀포기·자갈·고랑 등).</summary>
    public static Color AccentOf(TileType tile) => tile switch
    {
        TileType.Grass => new Color(74, 124, 60),
        TileType.Dirt => new Color(114, 88, 58),
        TileType.Road => new Color(152, 134, 98),
        TileType.Sand => new Color(206, 186, 130),
        TileType.Farmland => new Color(96, 66, 42),
        TileType.Floor => new Color(128, 124, 120),
        TileType.Bridge => new Color(112, 78, 46),
        TileType.Water => new Color(92, 150, 206),
        TileType.Cliff => new Color(80, 74, 70),
        TileType.Wall => new Color(96, 82, 68),
        _ => Color.Magenta,
    };

    /// <summary>가장 밝은 색(윗면·물마루·물가 선).</summary>
    public static Color HighlightOf(TileType tile) => tile switch
    {
        TileType.Grass => new Color(122, 172, 92),
        TileType.Dirt => new Color(158, 130, 94),
        TileType.Road => new Color(198, 182, 148),
        TileType.Sand => new Color(240, 226, 182),
        TileType.Farmland => new Color(142, 106, 72),
        TileType.Floor => new Color(178, 174, 168),
        TileType.Bridge => new Color(176, 136, 92),
        TileType.Water => new Color(150, 200, 232),
        TileType.Cliff => new Color(138, 132, 124),
        TileType.Wall => new Color(150, 134, 116),
        _ => Color.Magenta,
    };
}
