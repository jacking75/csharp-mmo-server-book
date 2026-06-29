using Microsoft.Xna.Framework;
using TestClient.Core;
using TestClient.Model;

namespace TestClient.Rendering;

/// <summary>
/// 맵에 배치된 오브젝트(나무·바위·동굴 입구)를 카메라 기준으로 그린다.
/// 풋프린트 전체를 플레이스홀더 단색으로 칠하고, 옵션으로 콜리전 영역을 덧그린다.
/// 외형은 <see cref="ObjectPalette"/>가 제공한다.
/// </summary>
public static class ObjectRenderer
{
    /// <param name="showCollision">콜리전 영역을 반투명 빨강으로 덧그릴지 여부(디버그).</param>
    public static void Draw(GameContext ctx, MapData map, Vector2 camera, bool showCollision)
    {
        int ts = map.TileSize;

        foreach (MapObject obj in map.Objects)
        {
            ObjectDef def = ObjectCatalog.Of(obj.Type);
            int sx = (int)(obj.TileX * ts - camera.X);
            int sy = (int)(obj.TileY * ts - camera.Y);
            var dest = new Rectangle(sx, sy, def.Width * ts, def.Height * ts);

            // 화면 밖이면 건너뛴다.
            if (dest.Right < 0 || dest.Bottom < 0 || dest.Left > ctx.ScreenWidth || dest.Top > ctx.ScreenHeight)
                continue;

            DrawObject(ctx, obj.Type, dest);

            if (showCollision)
                DrawCollision(ctx, def, sx, sy, ts);
        }
    }

    // 오브젝트 한 개를 그린다. ── 스프라이트 교체 지점 ──
    // 지금은 풋프린트를 팔레트 단색으로 채운다. 텍스처 도입 시 여기서 ctx.Assets.Get(...) 로 바꾼다.
    private static void DrawObject(GameContext ctx, ObjectType type, Rectangle dest)
        => Ui.FillRect(ctx, dest, ObjectPalette.ColorOf(type));

    private static readonly Color CollisionFill = new(220, 40, 40, 70);
    private static readonly Color CollisionLine = new(220, 40, 40);

    // 막히는 상대 타일 영역을 화면 좌표로 옮겨 반투명 빨강으로 덧그린다.
    private static void DrawCollision(GameContext ctx, ObjectDef def, int sx, int sy, int ts)
    {
        Rectangle c = def.Collision;
        var box = new Rectangle(sx + c.X * ts, sy + c.Y * ts, c.Width * ts, c.Height * ts);
        Ui.FillRect(ctx, box, CollisionFill);
        Ui.Border(ctx, box, 2, CollisionLine);
    }
}
