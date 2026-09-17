using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Microsoft.Xna.Framework;
using SharedWorld;
using TestClient.Core;

namespace TestClient.Rendering;

public static class ObjectRenderer
{
    private static readonly ConditionalWeakTable<MapDefinition, HashSet<Point>> Fences = new();

    public static int DrawUntil(GameContext ctx, MapDefinition map, Vector2 camera, int start, float untilFeetY, bool showCollision, float time)
    {
        int ts = map.TileSize, index = start;
        var fences = Fences.GetValue(map, value => value.Objects.Where(p => p.Type == MapObjectType.Fence).Select(p => new Point(p.TileX, p.TileY)).ToHashSet());
        for (; index < map.Objects.Count; index++)
        {
            var p = map.Objects[index];
            var definition = MapObjectCatalog.Of(p.Type);
            if ((p.TileY + definition.Height) * ts > untilFeetY) break;
            var dest = new Rectangle((int)(p.TileX * ts - camera.X), (int)(p.TileY * ts - camera.Y), definition.Width * ts, definition.Height * ts);
            if (dest.Right < 0 || dest.Bottom < 0 || dest.Left > ctx.ScreenWidth || dest.Top > ctx.ScreenHeight) continue;
            int v = (int)((uint)(p.TileX * 7 + p.TileY * 13) % 12);
            string key = p.Type switch
            {
                MapObjectType.Tree => $"obj_tree_{v % 3 + 1}",
                MapObjectType.PineTree => $"obj_pine_tree_{v % 2 + 1}",
                MapObjectType.Bush => $"obj_bush_{v % 2 + 1}",
                MapObjectType.Flower => $"obj_flower_{v % 4 + 1}",
                MapObjectType.Crop => $"obj_crop_{v % 2 + 1}",
                MapObjectType.Rock => $"obj_rock_{v % 3 + 1}",
                MapObjectType.Stump => "obj_stump",
                MapObjectType.House => $"obj_house_{v % 2 + 1}",
                MapObjectType.Hut => "obj_hut",
                MapObjectType.Well => "obj_well",
                MapObjectType.Fence => "obj_fence_" + FenceKey(fences, p.TileX, p.TileY),
                MapObjectType.Lamp => "obj_lamp",
                MapObjectType.Signpost => "obj_signpost",
                MapObjectType.Campfire => "obj_campfire",
                MapObjectType.Crate => $"obj_crate_{v % 2 + 1}",
                MapObjectType.CaveEntrance => "obj_cave_entrance",
                MapObjectType.Inn => "obj_inn",
                MapObjectType.Shop => "obj_shop",
                MapObjectType.Blacksmith => "obj_blacksmith",
                MapObjectType.Church => "obj_church",
                MapObjectType.Tower => "obj_tower",
                MapObjectType.CastleWall => "obj_castle_wall",
                MapObjectType.CastleGate => "obj_castle_gate",
                MapObjectType.Statue => "obj_statue",
                MapObjectType.RuinedColumn => "obj_ruined_column",
                MapObjectType.Torch => "obj_torch",
                MapObjectType.Skull => "obj_skull",
                MapObjectType.TreasureChest => "obj_treasure_chest",
                MapObjectType.Stalagmite => "obj_stalagmite",
                _ => throw new ArgumentOutOfRangeException(nameof(p.Type))
            };
            if (p.Type is not (MapObjectType.Flower or MapObjectType.Crop or MapObjectType.Fence))
                Ui.FillEllipse(ctx, new Rectangle(dest.X + dest.Width / 5, dest.Bottom - 12, dest.Width * 3 / 5, 9), Color.Black * .22f);
            if (p.Type is MapObjectType.Lamp or MapObjectType.Campfire or MapObjectType.Torch)
            {
                int y = p.Type is MapObjectType.Lamp or MapObjectType.Torch ? dest.Y + 28 : dest.Bottom - 24;
                ctx.Assets.Draw(ctx.SpriteBatch, p.Type == MapObjectType.Lamp ? "fx_lamp_glow" : "fx_campfire_glow",
                    new Rectangle(dest.Center.X - 48, y - 48, 96, 96), color: Color.White * (.8f + .2f * MathF.Sin(time * 5)));
            }
            ctx.Assets.Draw(ctx.SpriteBatch, key, dest, time + v * .17f);
            if (showCollision && definition.CollisionWidth > 0 && definition.CollisionHeight > 0)
            {
                var box = new Rectangle(dest.X + definition.CollisionX * ts, dest.Y + definition.CollisionY * ts, definition.CollisionWidth * ts, definition.CollisionHeight * ts);
                Ui.FillRect(ctx, box, new Color(220, 40, 40) * .3f); Ui.Border(ctx, box, 2, new Color(220, 40, 40));
            }
        }
        return index;
    }

    private static string FenceKey(HashSet<Point> fences, int x, int y)
    {
        bool n = fences.Contains(new(x,y-1)), s = fences.Contains(new(x,y+1));
        bool e = fences.Contains(new(x+1,y)), w = fences.Contains(new(x-1,y));
        if (n && e && !s && !w) return "corner_ne";
        if (n && w && !s && !e) return "corner_nw";
        if (s && e && !n && !w) return "corner_se";
        if (s && w && !n && !e) return "corner_sw";
        return e || w ? "h" : n || s ? "v" : "post";
    }
}
