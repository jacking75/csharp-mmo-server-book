using System;
using Microsoft.Xna.Framework;
using SharedWorld;
using TestClient.Core;

namespace TestClient.Rendering;

/// <summary>화면 안 타일만 그리며 이웃 지형에 따라 경계 오버레이를 선택한다.</summary>
public static class TileRenderer
{
    public static void Draw(GameContext ctx, MapDefinition map, Vector2 camera, float time)
    {
        int ts = map.TileSize;
        int minX = Math.Max(0, (int)(camera.X / ts)), minY = Math.Max(0, (int)(camera.Y / ts));
        int maxX = Math.Min(map.Width - 1, (int)((camera.X + ctx.ScreenWidth) / ts));
        int maxY = Math.Min(map.Height - 1, (int)((camera.Y + ctx.ScreenHeight) / ts));
        for (int y = minY; y <= maxY; y++) for (int x = minX; x <= maxX; x++)
        {
            TileType type = map.TileAt(x, y);
            var dest = new Rectangle((int)(x * ts - camera.X), (int)(y * ts - camera.Y), ts, ts);
            int v = Hash(x, y);
            bool vertical = map.TileAt(x, y - 1) == type || map.TileAt(x, y + 1) == type;
            string key = type switch
            {
                TileType.Grass => $"tile_grass_{v % 4 + 1}",
                TileType.Dirt => $"tile_dirt_{v % 2 + 1}",
                TileType.Road => $"tile_road_{v % 2 + 1}",
                TileType.Sand => $"tile_sand_{v % 2 + 1}",
                TileType.Farmland => "tile_farmland_" + (vertical ? "v" : "h"),
                TileType.Floor => $"tile_floor_{v % 2 + 1}",
                TileType.Bridge => "tile_bridge_" + (vertical ? "h" : "v"),
                TileType.Water => "tile_water",
                TileType.Cave => $"tile_cave_{v % 2 + 1}",
                TileType.Lava => $"tile_lava_{v % 2 + 1}",
                TileType.Snow => $"tile_snow_{v % 2 + 1}",
                TileType.Swamp => $"tile_swamp_{v % 2 + 1}",
                TileType.Cliff => map.IsTileWalkable(x, y + 1) ? "tile_cliff_face" : "tile_cliff_top",
                TileType.Wall => map.IsTileWalkable(x, y + 1) ? $"tile_wall_face_{v % 2 + 1}" : "tile_wall_top",
                _ => throw new ArgumentOutOfRangeException(nameof(type))
            };
            ctx.Assets.Draw(ctx.SpriteBatch, key, dest, time);
            DrawEdges(ctx, map, type, x, y, dest);
        }
        foreach (var portal in map.Portals)
        {
            var rect = new Rectangle((int)(portal.X - camera.X), (int)(portal.Y - camera.Y), (int)portal.Width, (int)portal.Height);
            if (rect.Right >= 0 && rect.Bottom >= 0 && rect.Left < ctx.ScreenWidth && rect.Top < ctx.ScreenHeight)
                ctx.Assets.Draw(ctx.SpriteBatch, "fx_portal", rect, time);
        }
    }

    private static readonly (int X, int Y, string Side)[] Edges = { (0,-1,"n"), (0,1,"s"), (-1,0,"w"), (1,0,"e") };
    private static void DrawEdges(GameContext ctx, MapDefinition map, TileType tile, int x, int y, Rectangle dest)
    {
        string prefix = tile switch { TileType.Water => "tile_water_shore_", TileType.Bridge => "tile_bridge_rail_", TileType.Cliff => "tile_cliff_edge_", _ => null };
        if (prefix is null) return;
        foreach (var edge in Edges)
        {
            var next = map.TileAt(x + edge.X, y + edge.Y);
            bool draw = tile == TileType.Bridge ? next == TileType.Water : next != tile;
            if (draw) ctx.Assets.Draw(ctx.SpriteBatch, prefix + edge.Side, dest);
        }
        if (tile != TileType.Water) return;
        foreach (var (dx, dy, side) in new[] { (-1,-1,"nw"), (1,-1,"ne"), (-1,1,"sw"), (1,1,"se") })
            if (map.TileAt(x + dx, y) == tile && map.TileAt(x, y + dy) == tile && map.TileAt(x + dx, y + dy) != tile)
                ctx.Assets.Draw(ctx.SpriteBatch, prefix + side, dest);
    }

    private static int Hash(int x, int y)
    {
        uint value = unchecked((uint)(x * 73856093 ^ y * 19349663));
        value ^= value >> 13; value *= 2246822519; value ^= value >> 16;
        return (int)(value & 0x7FFFFFF);
    }
}
