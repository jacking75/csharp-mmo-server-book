using System;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using SharedWorld;
using TestClient.Core;

namespace TestClient.Rendering;

/// <summary>
/// 맵 전체를 화면 구석에 보여 주는 미니맵이다. 지형은 타일 하나를 픽셀 몇 개로 구운 텍스처 한 장으로
/// 그리고 그 위에 현재 화면 범위와 엔티티 점을 얹는다. 텍스처는 맵마다 한 번만 만든다.
/// </summary>
public sealed class Minimap : IDisposable
{
    private const int MaxWidth = 300;
    private const int MaxHeight = 200;
    private const int Margin = 16;

    private readonly MapDefinition _map;
    private readonly Texture2D _terrain;
    private readonly int _pixelsPerTile;

    public int MapId => _map.MapId;

    public Minimap(GraphicsDevice device, MapDefinition map)
    {
        _map = map;
        _pixelsPerTile = Math.Max(1, Math.Min(MaxWidth / map.Width, MaxHeight / map.Height));

        int width = map.Width * _pixelsPerTile;
        int height = map.Height * _pixelsPerTile;
        var pixels = new Color[width * height];
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                int tileX = x / _pixelsPerTile;
                int tileY = y / _pixelsPerTile;
                Color color = TilePalette.BaseOf(map.TileAt(tileX, tileY));
                // 지나갈 수 없는 칸은 어둡게 칠해 숲·건물·물이 한눈에 드러나게 한다.
                pixels[y * width + x] = map.IsTileWalkable(tileX, tileY) ? color : Color.Lerp(color, Color.Black, 0.35f);
            }
        }

        _terrain = new Texture2D(device, width, height);
        _terrain.SetData(pixels);
    }

    /// <summary>지형과 현재 화면 범위를 그린다.</summary>
    public void Draw(GameContext ctx, Vector2 camera)
    {
        Rectangle panel = Panel(ctx);
        Ui.FillRect(ctx, new Rectangle(panel.X - 4, panel.Y - 4, panel.Width + 8, panel.Height + 8), Color.Black * 0.5f);
        ctx.SpriteBatch.Draw(_terrain, panel, Color.White * 0.92f);
        Ui.NineSlice(ctx, "ui_minimap_frame", new Rectangle(panel.X - 6, panel.Y - 6, panel.Width + 12, panel.Height + 12), drawCenter: false);

        var view = new Rectangle(
            panel.X + (int)(camera.X / _map.TileSize * _pixelsPerTile),
            panel.Y + (int)(camera.Y / _map.TileSize * _pixelsPerTile),
            Math.Max(4, ctx.ScreenWidth * _pixelsPerTile / _map.TileSize),
            Math.Max(4, ctx.ScreenHeight * _pixelsPerTile / _map.TileSize));
        Ui.Border(ctx, view, 1, Color.White * 0.85f);
    }

    /// <summary>맵 좌표의 엔티티를 점으로 찍는다.</summary>
    public void DrawEntity(GameContext ctx, Vector2 worldPosition, Color color, int size)
    {
        Rectangle panel = Panel(ctx);
        int x = panel.X + (int)(worldPosition.X / _map.TileSize * _pixelsPerTile);
        int y = panel.Y + (int)(worldPosition.Y / _map.TileSize * _pixelsPerTile);
        Ui.FillRect(ctx, new Rectangle(x - size / 2, y - size / 2, size, size), color);
    }

    public void Dispose() => _terrain.Dispose();

    private Rectangle Panel(GameContext ctx)
        => new(ctx.ScreenWidth - _terrain.Width - Margin, ctx.ScreenHeight - _terrain.Height - Margin, _terrain.Width, _terrain.Height);
}
