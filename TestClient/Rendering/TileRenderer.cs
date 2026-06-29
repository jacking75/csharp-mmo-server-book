using System;
using Microsoft.Xna.Framework;
using TestClient.Core;
using TestClient.Model;

namespace TestClient.Rendering;

/// <summary>
/// 격자 타일맵의 바닥(Ground) 레이어를 카메라 위치 기준으로 그린다. 화면에 걸치는 칸만
/// 그린다(컬링). 나무·바위 등 개별 오브젝트는 <see cref="ObjectRenderer"/>가 따로 그린다.
/// 외형은 현재 플레이스홀더 단색(<see cref="TilePalette"/>)이다.
/// </summary>
public static class TileRenderer
{
    /// <param name="camera">맵의 (0,0)이 화면 좌상단에서 얼마나 떨어져 있는지(픽셀).</param>
    public static void Draw(GameContext ctx, MapData map, Vector2 camera)
    {
        int ts = map.TileSize;

        // 화면에 보이는 타일 인덱스 범위만 순회한다(맵이 화면보다 커도 비용이 일정).
        int minX = Math.Max(0, (int)(camera.X / ts));
        int minY = Math.Max(0, (int)(camera.Y / ts));
        int maxX = Math.Min(map.Width - 1, (int)((camera.X + ctx.ScreenWidth) / ts));
        int maxY = Math.Min(map.Height - 1, (int)((camera.Y + ctx.ScreenHeight) / ts));

        for (int y = minY; y <= maxY; y++)
        {
            for (int x = minX; x <= maxX; x++)
            {
                int sx = (int)(x * ts - camera.X);
                int sy = (int)(y * ts - camera.Y);
                var dest = new Rectangle(sx, sy, ts, ts);
                DrawTile(ctx, map.Ground.Get(x, y), dest);
            }
        }
    }

    // 타일 한 칸을 그린다. ── 스프라이트 교체 지점 ──
    // 지금은 팔레트 단색으로 채운다. 텍스처 도입 시 여기서 ctx.Assets.Get(...) 로 바꾼다.
    private static void DrawTile(GameContext ctx, TileType type, Rectangle dest)
        => Ui.FillRect(ctx, dest, TilePalette.ColorOf(type));
}
