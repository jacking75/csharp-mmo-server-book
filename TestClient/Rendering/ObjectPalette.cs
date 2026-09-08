using Microsoft.Xna.Framework;

namespace TestClient.Rendering;

/// <summary>
/// 오브젝트를 그릴 때 쓰는 색 모음이다. 색은 여기서만 정의하고 모양은 <see cref="ObjectRenderer"/>가 만든다.
/// </summary>
public static class ObjectPalette
{
    public static readonly Color Trunk = new(122, 84, 52);
    public static readonly Color TrunkDark = new(88, 60, 38);
    public static readonly Color Leaf = new(64, 134, 66);
    public static readonly Color LeafLight = new(96, 172, 88);
    public static readonly Color LeafDark = new(40, 96, 52);
    public static readonly Color Pine = new(44, 106, 74);
    public static readonly Color PineLight = new(62, 132, 92);

    public static readonly Color Stone = new(140, 138, 134);
    public static readonly Color StoneLight = new(176, 174, 168);
    public static readonly Color StoneDark = new(96, 94, 92);

    public static readonly Color Wood = new(164, 120, 76);
    public static readonly Color WoodDark = new(120, 84, 52);
    public static readonly Color WoodLight = new(196, 154, 104);

    public static readonly Color Wall = new(228, 214, 188);
    public static readonly Color WallShade = new(198, 182, 156);
    public static readonly Color Roof = new(178, 78, 62);
    public static readonly Color RoofDark = new(140, 56, 46);
    public static readonly Color Window = new(126, 190, 220);
    public static readonly Color Door = new(104, 70, 44);

    public static readonly Color Fire = new(238, 148, 54);
    public static readonly Color FireCore = new(252, 226, 140);
    public static readonly Color Cave = new(26, 22, 32);
    public static readonly Color Crop = new(126, 178, 82);

    /// <summary>꽃은 배치 좌표에 따라 색이 달라진다.</summary>
    public static readonly Color[] Flowers =
    [
        new(232, 96, 112),
        new(240, 200, 88),
        new(196, 132, 232),
        new(236, 240, 244),
    ];
}
