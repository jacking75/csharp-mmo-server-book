using Microsoft.Xna.Framework;
using TestClient.Model;

namespace TestClient.Rendering;

/// <summary>
/// 오브젝트 외형을 제공한다. 지금은 플레이스홀더 단색이다.
/// 스프라이트를 도입할 때는 이 색 테이블을 텍스처 키 테이블로 바꾸고
/// <see cref="ObjectRenderer"/>의 DrawObject 한 곳만 수정하면 된다.
/// </summary>
public static class ObjectPalette
{
    public static Color ColorOf(ObjectType type) => type switch
    {
        ObjectType.Tree => new Color(46, 96, 52),
        ObjectType.Rock => new Color(120, 118, 116),
        ObjectType.CaveEntrance => new Color(30, 26, 36),
        _ => Color.Magenta,
    };
}
