using System;
using Microsoft.Xna.Framework;
using SharedWorld;
using TestClient.Core;

namespace TestClient.Rendering;

/// <summary>
/// 바닥 타일을 카메라 위치 기준으로 그린다. 화면에 걸치는 칸만 순회하므로(컬링) 맵이 커져도
/// 비용이 일정하다. 칸마다 좌표로 정해지는 무늬를 얹어 같은 종류라도 격자가 반복돼 보이지 않게 하고,
/// 이웃과 종류가 다른 경계에는 물가·난간·절벽 그림자를 그려 지형 모양을 또렷하게 만든다.
/// 나무·집 같은 개별 오브젝트는 <see cref="ObjectRenderer"/>가 따로 그린다.
/// </summary>
public static class TileRenderer
{
    /// <param name="camera">맵의 (0,0)이 화면 좌상단에서 얼마나 떨어져 있는지(픽셀).</param>
    /// <param name="time">물결·포털 빛에 쓰는 누적 시간(초).</param>
    public static void Draw(GameContext ctx, MapDefinition map, Vector2 camera, float time)
    {
        int ts = map.TileSize;
        int minX = Math.Max(0, (int)(camera.X / ts));
        int minY = Math.Max(0, (int)(camera.Y / ts));
        int maxX = Math.Min(map.Width - 1, (int)((camera.X + ctx.ScreenWidth) / ts));
        int maxY = Math.Min(map.Height - 1, (int)((camera.Y + ctx.ScreenHeight) / ts));

        for (int y = minY; y <= maxY; y++)
        {
            for (int x = minX; x <= maxX; x++)
            {
                TileType tile = map.TileAt(x, y);
                var dest = new Rectangle((int)(x * ts - camera.X), (int)(y * ts - camera.Y), ts, ts);

                Ui.FillRect(ctx, dest, Shade(TilePalette.BaseOf(tile), x, y));
                DrawPattern(ctx, tile, x, y, dest, time);
                DrawSeams(ctx, map, tile, x, y, dest);
            }
        }

        DrawPortals(ctx, map, camera, time);
    }

    // 칸마다 밝기를 조금씩 흔들어 같은 색이 넓게 이어지는 느낌을 없앤다.
    private static Color Shade(Color color, int x, int y)
    {
        int delta = Hash(x, y, 7) % 13 - 6;
        return new Color(Channel(color.R + delta), Channel(color.G + delta), Channel(color.B + delta));
    }

    private static int Channel(int value) => Math.Clamp(value, 0, 255);

    private static void DrawPattern(GameContext ctx, TileType tile, int x, int y, Rectangle dest, float time)
    {
        Color accent = TilePalette.AccentOf(tile);
        Color highlight = TilePalette.HighlightOf(tile);

        switch (tile)
        {
            case TileType.Grass:
                for (int i = 0; i < 3; i++)
                {
                    int px = dest.X + 6 + Hash(x, y, i) % (dest.Width - 16);
                    int py = dest.Y + 6 + Hash(x, y, i + 8) % (dest.Height - 16);
                    Ui.FillRect(ctx, new Rectangle(px, py, 3, 8), accent);
                    Ui.FillRect(ctx, new Rectangle(px + 4, py + 3, 3, 5), highlight);
                }
                break;

            case TileType.Dirt:
            case TileType.Sand:
                for (int i = 0; i < 5; i++)
                {
                    int px = dest.X + 4 + Hash(x, y, i) % (dest.Width - 12);
                    int py = dest.Y + 4 + Hash(x, y, i + 8) % (dest.Height - 10);
                    Ui.FillRect(ctx, new Rectangle(px, py, 6, 3), i % 2 == 0 ? accent : highlight);
                }
                break;

            case TileType.Road:
                for (int i = 0; i < 6; i++)
                {
                    int px = dest.X + 4 + Hash(x, y, i) % (dest.Width - 14);
                    int py = dest.Y + 4 + Hash(x, y, i + 8) % (dest.Height - 12);
                    Ui.FillRect(ctx, new Rectangle(px, py, 8, 5), i % 3 == 0 ? highlight : accent);
                }
                break;

            case TileType.Farmland:
                for (int row = 10; row < dest.Height; row += 16)
                {
                    Ui.FillRect(ctx, new Rectangle(dest.X, dest.Y + row, dest.Width, 5), accent);
                    Ui.FillRect(ctx, new Rectangle(dest.X, dest.Y + row + 5, dest.Width, 2), highlight);
                }
                break;

            case TileType.Floor:
                // 석재 이음새로 칸을 네 조각으로 나눈다.
                Ui.FillRect(ctx, new Rectangle(dest.X, dest.Y, dest.Width, 2), accent);
                Ui.FillRect(ctx, new Rectangle(dest.X, dest.Y, 2, dest.Height), accent);
                Ui.FillRect(ctx, new Rectangle(dest.X, dest.Y + dest.Height / 2, dest.Width, 2), accent);
                Ui.FillRect(ctx, new Rectangle(dest.X + dest.Width / 2, dest.Y, 2, dest.Height), accent);
                break;

            case TileType.Bridge:
                for (int plank = 6; plank < dest.Height; plank += 12)
                    Ui.FillRect(ctx, new Rectangle(dest.X, dest.Y + plank, dest.Width, 3), accent);
                break;

            case TileType.Water:
                for (int i = 0; i < 2; i++)
                {
                    float wave = MathF.Sin(time * 1.5f + x * 0.9f + y * 0.6f + i * 2.2f);
                    int px = dest.X + 12 + (int)(wave * 9f) + i * 18;
                    int py = dest.Y + 16 + i * 26;
                    Ui.FillRect(ctx, new Rectangle(px, py, 20, 3), accent);
                    Ui.FillRect(ctx, new Rectangle(px + 6, py + 4, 10, 2), highlight);
                }
                break;

            case TileType.Cliff:
            case TileType.Wall:
                // 윗면을 밝게 아랫면을 어둡게 해 높이가 있는 지형처럼 보이게 한다.
                Ui.FillRect(ctx, new Rectangle(dest.X, dest.Y, dest.Width, 7), highlight);
                Ui.FillRect(ctx, new Rectangle(dest.X, dest.Bottom - 9, dest.Width, 9), accent);
                if (tile == TileType.Wall) DrawBricks(ctx, y, dest, accent);
                else DrawCracks(ctx, x, y, dest, accent);
                break;
        }
    }

    private static void DrawBricks(GameContext ctx, int y, Rectangle dest, Color accent)
    {
        for (int row = 16; row < dest.Height - 10; row += 16)
            Ui.FillRect(ctx, new Rectangle(dest.X, dest.Y + row, dest.Width, 2), accent);
        int offset = y % 2 == 0 ? dest.Width / 2 : 0;
        Ui.FillRect(ctx, new Rectangle(dest.X + offset, dest.Y + 7, 2, dest.Height - 16), accent);
    }

    private static void DrawCracks(GameContext ctx, int x, int y, Rectangle dest, Color accent)
    {
        for (int i = 0; i < 3; i++)
        {
            int px = dest.X + 6 + Hash(x, y, i) % (dest.Width - 24);
            int py = dest.Y + 12 + Hash(x, y, i + 8) % (dest.Height - 30);
            Ui.FillRect(ctx, new Rectangle(px, py, 16, 3), accent);
        }
    }

    // 이웃과 종류가 다른 경계에만 물가·난간·절벽 그림자를 얹는다.
    private static void DrawSeams(GameContext ctx, MapDefinition map, TileType tile, int x, int y, Rectangle dest)
    {
        if (tile == TileType.Water)
        {
            Color shore = TilePalette.HighlightOf(TileType.Water);
            if (map.TileAt(x, y - 1) != TileType.Water) Ui.FillRect(ctx, new Rectangle(dest.X, dest.Y, dest.Width, 3), shore);
            if (map.TileAt(x, y + 1) != TileType.Water) Ui.FillRect(ctx, new Rectangle(dest.X, dest.Bottom - 3, dest.Width, 3), shore);
            if (map.TileAt(x - 1, y) != TileType.Water) Ui.FillRect(ctx, new Rectangle(dest.X, dest.Y, 3, dest.Height), shore);
            if (map.TileAt(x + 1, y) != TileType.Water) Ui.FillRect(ctx, new Rectangle(dest.Right - 3, dest.Y, 3, dest.Height), shore);
            return;
        }

        if (tile == TileType.Bridge)
        {
            Color rail = TilePalette.AccentOf(TileType.Bridge);
            if (map.TileAt(x, y - 1) != TileType.Bridge) Ui.FillRect(ctx, new Rectangle(dest.X, dest.Y, dest.Width, 6), rail);
            if (map.TileAt(x, y + 1) != TileType.Bridge) Ui.FillRect(ctx, new Rectangle(dest.X, dest.Bottom - 6, dest.Width, 6), rail);
            return;
        }

        if (!tile.BlocksMovement() && map.TileAt(x, y - 1).BlocksMovement())
            Ui.FillRect(ctx, new Rectangle(dest.X, dest.Y, dest.Width, 10), Color.Black * 0.18f);
    }

    // 포털 칸은 맥동하는 빛으로 표시한다.
    private static void DrawPortals(GameContext ctx, MapDefinition map, Vector2 camera, float time)
    {
        foreach (PortalDefinition portal in map.Portals)
        {
            var rect = new Rectangle((int)(portal.X - camera.X), (int)(portal.Y - camera.Y), (int)portal.Width, (int)portal.Height);
            if (rect.Right < 0 || rect.Bottom < 0 || rect.Left > ctx.ScreenWidth || rect.Top > ctx.ScreenHeight)
                continue;

            float pulse = 0.5f + 0.5f * MathF.Sin(time * 2.4f);
            Ui.FillEllipse(ctx, rect, new Color(90, 200, 240) * (0.22f + 0.18f * pulse));
            var core = new Rectangle(rect.X + rect.Width / 4, rect.Y + rect.Height / 3, rect.Width / 2, rect.Height / 3);
            Ui.FillEllipse(ctx, core, new Color(200, 240, 255) * (0.35f + 0.3f * pulse));
        }
    }

    // 좌표로 정해지는 값이라 카메라가 움직여도 무늬가 흔들리지 않는다.
    private static int Hash(int x, int y, int salt)
    {
        uint value = (uint)(x * 73856093 ^ y * 19349663 ^ salt * 83492791);
        value ^= value >> 13;
        value *= 2246822519;
        value ^= value >> 16;
        return (int)(value & 0x7FFFFFF);
    }
}
