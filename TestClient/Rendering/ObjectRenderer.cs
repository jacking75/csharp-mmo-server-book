using System;
using Microsoft.Xna.Framework;
using SharedWorld;
using TestClient.Core;

namespace TestClient.Rendering;

/// <summary>
/// 맵에 배치된 오브젝트(나무·집·우물 등)를 카메라 기준으로 그린다.
/// 맵 자료의 오브젝트는 발치(풋프린트 아랫줄) 순으로 정렬돼 있으므로, 캐릭터를 사이에 끼워 그리면
/// 캐릭터가 나무나 집 뒤로 걸어 들어가는 원근이 만들어진다.
/// </summary>
public static class ObjectRenderer
{
    /// <summary>
    /// 발치가 <paramref name="untilFeetY"/>(맵 픽셀 y)보다 위에 있는 오브젝트를 <paramref name="start"/>부터
    /// 차례로 그리고, 다음에 그릴 위치를 돌려준다.
    /// </summary>
    /// <param name="showCollision">콜리전 영역을 반투명 빨강으로 덧그릴지 여부(디버그).</param>
    public static int DrawUntil(GameContext ctx, MapDefinition map, Vector2 camera, int start, float untilFeetY, bool showCollision, float time)
    {
        int ts = map.TileSize;
        int index = start;

        for (; index < map.Objects.Count; index++)
        {
            MapObjectPlacement placement = map.Objects[index];
            MapObjectDefinition definition = MapObjectCatalog.Of(placement.Type);
            if ((placement.TileY + definition.Height) * ts > untilFeetY)
                break;

            var dest = new Rectangle(
                (int)(placement.TileX * ts - camera.X),
                (int)(placement.TileY * ts - camera.Y),
                definition.Width * ts,
                definition.Height * ts);

            // 화면 밖이면 건너뛴다.
            if (dest.Right < 0 || dest.Bottom < 0 || dest.Left > ctx.ScreenWidth || dest.Top > ctx.ScreenHeight)
                continue;

            Draw(ctx, placement, dest, time);
            if (showCollision)
                DrawCollision(ctx, definition, dest, ts);
        }

        return index;
    }

    private static void Draw(GameContext ctx, MapObjectPlacement placement, Rectangle dest, float time)
    {
        // 같은 종류라도 배치 좌표에 따라 조금씩 다르게 그린다.
        int variation = placement.TileX * 7 + placement.TileY * 13;

        switch (placement.Type)
        {
            case MapObjectType.Tree: DrawTree(ctx, dest, variation); break;
            case MapObjectType.PineTree: DrawPineTree(ctx, dest); break;
            case MapObjectType.Bush: DrawBush(ctx, dest); break;
            case MapObjectType.Flower: DrawFlower(ctx, dest, variation); break;
            case MapObjectType.Crop: DrawCrop(ctx, dest); break;
            case MapObjectType.Rock: DrawRock(ctx, dest, variation); break;
            case MapObjectType.Stump: DrawStump(ctx, dest); break;
            case MapObjectType.House: DrawBuilding(ctx, dest, withWindows: true); break;
            case MapObjectType.Hut: DrawBuilding(ctx, dest, withWindows: false); break;
            case MapObjectType.Well: DrawWell(ctx, dest); break;
            case MapObjectType.Fence: DrawFence(ctx, dest); break;
            case MapObjectType.Lamp: DrawLamp(ctx, dest, time); break;
            case MapObjectType.Signpost: DrawSignpost(ctx, dest); break;
            case MapObjectType.Campfire: DrawCampfire(ctx, dest, time); break;
            case MapObjectType.Crate: DrawCrate(ctx, dest); break;
            case MapObjectType.CaveEntrance: DrawCaveEntrance(ctx, dest); break;
        }
    }

    // 발치에 깔리는 그림자. 오브젝트가 바닥에 붙어 보이게 한다.
    private static void DrawShadow(GameContext ctx, Rectangle dest, float widthRatio)
    {
        int width = (int)(dest.Width * widthRatio);
        int height = Math.Max(7, dest.Height / 14);
        Ui.FillEllipse(ctx, new Rectangle(dest.X + (dest.Width - width) / 2, dest.Bottom - height - 4, width, height), Color.Black * 0.22f);
    }

    private static void DrawTree(GameContext ctx, Rectangle dest, int variation)
    {
        DrawShadow(ctx, dest, 0.6f);

        int trunkWidth = dest.Width / 5;
        var trunk = new Rectangle(dest.X + (dest.Width - trunkWidth) / 2, dest.Y + dest.Height / 2, trunkWidth, dest.Height / 2 - 10);
        Ui.FillRect(ctx, trunk, ObjectPalette.Trunk);
        Ui.FillRect(ctx, new Rectangle(trunk.X, trunk.Y, trunk.Width / 3, trunk.Height), ObjectPalette.TrunkDark);

        int inset = variation % 3 * 3;
        var canopy = new Rectangle(dest.X + inset, dest.Y, dest.Width - inset * 2, dest.Height * 5 / 8);
        Ui.FillEllipse(ctx, canopy, ObjectPalette.LeafDark);
        Ui.FillEllipse(ctx, new Rectangle(canopy.X + canopy.Width / 10, canopy.Y + canopy.Height / 8, canopy.Width * 4 / 5, canopy.Height * 3 / 4), ObjectPalette.Leaf);
        Ui.FillEllipse(ctx, new Rectangle(canopy.X + canopy.Width / 6, canopy.Y + canopy.Height / 6, canopy.Width / 3, canopy.Height / 4), ObjectPalette.LeafLight);
    }

    private static void DrawPineTree(GameContext ctx, Rectangle dest)
    {
        DrawShadow(ctx, dest, 0.5f);

        int trunkWidth = dest.Width / 6;
        Ui.FillRect(ctx, new Rectangle(dest.X + (dest.Width - trunkWidth) / 2, dest.Y + dest.Height * 3 / 4, trunkWidth, dest.Height / 4 - 8), ObjectPalette.Trunk);

        for (int layer = 0; layer < 3; layer++)
        {
            int width = dest.Width - (2 - layer) * dest.Width / 6;
            var band = new Rectangle(dest.X + (dest.Width - width) / 2, dest.Y + layer * dest.Height / 5, width, dest.Height * 2 / 5);
            Ui.FillTriangleUp(ctx, band, layer % 2 == 0 ? ObjectPalette.PineLight : ObjectPalette.Pine);
        }
    }

    private static void DrawBush(GameContext ctx, Rectangle dest)
    {
        DrawShadow(ctx, dest, 0.7f);
        var body = new Rectangle(dest.X + 4, dest.Y + dest.Height / 3, dest.Width - 8, dest.Height * 2 / 3 - 6);
        Ui.FillEllipse(ctx, body, ObjectPalette.LeafDark);
        Ui.FillEllipse(ctx, new Rectangle(body.X + 4, body.Y + 3, body.Width - 8, body.Height - 8), ObjectPalette.Leaf);
        Ui.FillEllipse(ctx, new Rectangle(body.X + 6, body.Y + 4, body.Width / 3, body.Height / 3), ObjectPalette.LeafLight);
    }

    private static void DrawFlower(GameContext ctx, Rectangle dest, int variation)
    {
        int centerX = dest.X + dest.Width / 2;
        int centerY = dest.Y + dest.Height / 2;
        Ui.FillRect(ctx, new Rectangle(centerX - 1, centerY, 3, dest.Height / 3), ObjectPalette.LeafDark);
        Ui.FillEllipse(ctx, new Rectangle(centerX - 10, centerY - 13, 20, 16), ObjectPalette.Flowers[variation % ObjectPalette.Flowers.Length]);
        Ui.FillEllipse(ctx, new Rectangle(centerX - 4, centerY - 8, 8, 7), ObjectPalette.FireCore);
    }

    private static void DrawCrop(GameContext ctx, Rectangle dest)
    {
        for (int i = 0; i < 3; i++)
        {
            int x = dest.X + 12 + i * 16;
            int bottom = dest.Bottom - 12;
            Ui.FillRect(ctx, new Rectangle(x, bottom - 22, 3, 22), ObjectPalette.LeafDark);
            Ui.FillEllipse(ctx, new Rectangle(x - 6, bottom - 30, 15, 12), ObjectPalette.Crop);
        }
    }

    private static void DrawRock(GameContext ctx, Rectangle dest, int variation)
    {
        DrawShadow(ctx, dest, 0.7f);
        int inset = 6 + variation % 3 * 2;
        var body = new Rectangle(dest.X + inset, dest.Y + dest.Height / 3, dest.Width - inset * 2, dest.Height * 2 / 3 - 8);
        Ui.FillEllipse(ctx, body, ObjectPalette.StoneDark);
        Ui.FillEllipse(ctx, new Rectangle(body.X + 3, body.Y + 2, body.Width - 6, body.Height - 8), ObjectPalette.Stone);
        Ui.FillEllipse(ctx, new Rectangle(body.X + 6, body.Y + 4, body.Width / 3, body.Height / 4), ObjectPalette.StoneLight);
    }

    private static void DrawStump(GameContext ctx, Rectangle dest)
    {
        DrawShadow(ctx, dest, 0.6f);
        var body = new Rectangle(dest.X + 14, dest.Y + dest.Height / 2, dest.Width - 28, dest.Height / 2 - 10);
        Ui.FillRect(ctx, body, ObjectPalette.TrunkDark);
        Ui.FillEllipse(ctx, new Rectangle(body.X - 3, body.Y - 8, body.Width + 6, 16), ObjectPalette.Trunk);
        Ui.FillEllipse(ctx, new Rectangle(body.X + 4, body.Y - 4, body.Width - 8, 8), ObjectPalette.WoodLight);
    }

    private static void DrawBuilding(GameContext ctx, Rectangle dest, bool withWindows)
    {
        DrawShadow(ctx, dest, 0.8f);

        var body = new Rectangle(dest.X + dest.Width / 10, dest.Y + dest.Height * 2 / 5, dest.Width * 4 / 5, dest.Height * 3 / 5 - 8);
        Ui.FillRect(ctx, body, ObjectPalette.Wall);
        Ui.FillRect(ctx, new Rectangle(body.X, body.Bottom - body.Height / 5, body.Width, body.Height / 5), ObjectPalette.WallShade);

        var roof = new Rectangle(dest.X, dest.Y, dest.Width, dest.Height * 2 / 5 + dest.Height / 12);
        Ui.FillTriangleUp(ctx, roof, ObjectPalette.Roof);
        Ui.FillRect(ctx, new Rectangle(roof.X, roof.Bottom - 8, roof.Width, 8), ObjectPalette.RoofDark);

        int doorWidth = body.Width / 4;
        var door = new Rectangle(body.X + (body.Width - doorWidth) / 2, body.Bottom - body.Height / 2, doorWidth, body.Height / 2);
        Ui.FillRect(ctx, door, ObjectPalette.Door);
        Ui.FillRect(ctx, new Rectangle(door.Right - 8, door.Y + door.Height / 2, 4, 4), ObjectPalette.WoodLight);

        if (!withWindows)
            return;

        int windowSize = body.Width / 6;
        foreach (int x in new[] { body.X + body.Width / 8, body.Right - body.Width / 8 - windowSize })
        {
            var window = new Rectangle(x, body.Y + body.Height / 5, windowSize, windowSize);
            Ui.FillRect(ctx, window, ObjectPalette.Window);
            Ui.Border(ctx, window, 3, ObjectPalette.WoodDark);
        }
    }

    private static void DrawWell(GameContext ctx, Rectangle dest)
    {
        DrawShadow(ctx, dest, 0.8f);

        var basin = new Rectangle(dest.X + 10, dest.Y + dest.Height / 2, dest.Width - 20, dest.Height / 2 - 8);
        Ui.FillEllipse(ctx, basin, ObjectPalette.StoneDark);
        Ui.FillEllipse(ctx, new Rectangle(basin.X + 4, basin.Y + 3, basin.Width - 8, basin.Height - 6), ObjectPalette.Stone);
        Ui.FillEllipse(ctx, new Rectangle(basin.X + 14, basin.Y + 8, basin.Width - 28, basin.Height - 16), TilePalette.BaseOf(TileType.Water));

        Ui.FillRect(ctx, new Rectangle(basin.X + 6, dest.Y + 16, 6, dest.Height / 2 - 10), ObjectPalette.WoodDark);
        Ui.FillRect(ctx, new Rectangle(basin.Right - 12, dest.Y + 16, 6, dest.Height / 2 - 10), ObjectPalette.WoodDark);
        Ui.FillTriangleUp(ctx, new Rectangle(dest.X + 4, dest.Y, dest.Width - 8, dest.Height / 3), ObjectPalette.Roof);
    }

    private static void DrawFence(GameContext ctx, Rectangle dest)
    {
        int top = dest.Y + dest.Height / 3;
        Ui.FillRect(ctx, new Rectangle(dest.X, top, dest.Width, 6), ObjectPalette.Wood);
        Ui.FillRect(ctx, new Rectangle(dest.X, top + 16, dest.Width, 6), ObjectPalette.WoodDark);
        Ui.FillRect(ctx, new Rectangle(dest.X + 6, top - 8, 8, dest.Height / 2), ObjectPalette.WoodDark);
        Ui.FillRect(ctx, new Rectangle(dest.Right - 14, top - 8, 8, dest.Height / 2), ObjectPalette.WoodDark);
    }

    private static void DrawLamp(GameContext ctx, Rectangle dest, float time)
    {
        DrawShadow(ctx, dest, 0.4f);

        int postWidth = 8;
        Ui.FillRect(ctx, new Rectangle(dest.X + (dest.Width - postWidth) / 2, dest.Y + dest.Height / 4, postWidth, dest.Height * 3 / 4 - 10), ObjectPalette.WoodDark);

        var head = new Rectangle(dest.X + dest.Width / 4, dest.Y + dest.Height / 8, dest.Width / 2, dest.Height / 6);
        float pulse = 0.75f + 0.25f * MathF.Sin(time * 3f);
        Ui.FillEllipse(ctx, new Rectangle(head.X - 12, head.Y - 12, head.Width + 24, head.Height + 24), ObjectPalette.Fire * (0.22f * pulse));
        Ui.FillRect(ctx, head, ObjectPalette.Fire * pulse);
        Ui.Border(ctx, head, 3, ObjectPalette.WoodDark);
    }

    private static void DrawSignpost(GameContext ctx, Rectangle dest)
    {
        DrawShadow(ctx, dest, 0.4f);

        Ui.FillRect(ctx, new Rectangle(dest.X + dest.Width / 2 - 4, dest.Y + dest.Height / 4, 8, dest.Height * 3 / 4 - 10), ObjectPalette.WoodDark);
        var board = new Rectangle(dest.X + 4, dest.Y + dest.Height / 5, dest.Width - 8, dest.Height / 6);
        Ui.FillRect(ctx, board, ObjectPalette.Wood);
        Ui.FillRect(ctx, new Rectangle(board.X + 6, board.Y + board.Height / 3, board.Width - 12, 3), ObjectPalette.WoodDark);
    }

    private static void DrawCampfire(GameContext ctx, Rectangle dest, float time)
    {
        int centerX = dest.X + dest.Width / 2;
        int bottom = dest.Bottom - 12;

        Ui.FillEllipse(ctx, new Rectangle(dest.X + 4, bottom - 12, dest.Width - 8, 18), ObjectPalette.StoneDark);
        Ui.FillRect(ctx, new Rectangle(centerX - 18, bottom - 8, 36, 6), ObjectPalette.WoodDark);
        Ui.FillRect(ctx, new Rectangle(centerX - 4, bottom - 14, 8, 14), ObjectPalette.Wood);

        float flicker = 0.8f + 0.2f * MathF.Sin(time * 9f);
        int flameHeight = (int)(dest.Height / 2 * flicker);
        Ui.FillEllipse(ctx, new Rectangle(centerX - 22, bottom - 26, 44, 30), ObjectPalette.Fire * 0.25f);
        Ui.FillTriangleUp(ctx, new Rectangle(centerX - 12, bottom - flameHeight, 24, flameHeight), ObjectPalette.Fire);
        Ui.FillTriangleUp(ctx, new Rectangle(centerX - 6, bottom - flameHeight * 2 / 3, 12, flameHeight * 2 / 3), ObjectPalette.FireCore);
    }

    private static void DrawCrate(GameContext ctx, Rectangle dest)
    {
        DrawShadow(ctx, dest, 0.7f);
        var body = new Rectangle(dest.X + 8, dest.Y + 14, dest.Width - 16, dest.Height - 26);
        Ui.FillRect(ctx, body, ObjectPalette.Wood);
        Ui.Border(ctx, body, 4, ObjectPalette.WoodDark);
        Ui.FillRect(ctx, new Rectangle(body.X, body.Y + body.Height / 2 - 2, body.Width, 5), ObjectPalette.WoodDark);
    }

    private static void DrawCaveEntrance(GameContext ctx, Rectangle dest)
    {
        // 윗줄은 절벽면, 아랫줄은 지나갈 수 있는 입구다.
        var face = new Rectangle(dest.X, dest.Y, dest.Width, dest.Height / 2);
        Ui.FillRect(ctx, face, ObjectPalette.StoneDark);
        Ui.FillRect(ctx, new Rectangle(face.X, face.Y, face.Width, 8), ObjectPalette.Stone);
        Ui.FillEllipse(ctx, new Rectangle(face.X + 6, face.Y + 6, face.Width / 3, face.Height / 3), ObjectPalette.Stone);

        var mouth = new Rectangle(dest.X + dest.Width / 6, dest.Y + dest.Height / 5, dest.Width * 2 / 3, dest.Height * 3 / 5);
        Ui.FillEllipse(ctx, mouth, ObjectPalette.Cave);
        Ui.FillRect(ctx, new Rectangle(mouth.X, mouth.Y + mouth.Height / 2, mouth.Width, mouth.Height / 2), ObjectPalette.Cave);
    }

    private static readonly Color CollisionFill = new Color(220, 40, 40) * 0.3f;
    private static readonly Color CollisionLine = new(220, 40, 40);

    // 막히는 상대 타일 영역을 화면 좌표로 옮겨 반투명 빨강으로 덧그린다.
    private static void DrawCollision(GameContext ctx, MapObjectDefinition definition, Rectangle dest, int tileSize)
    {
        if (definition.CollisionWidth <= 0 || definition.CollisionHeight <= 0)
            return;

        var box = new Rectangle(
            dest.X + definition.CollisionX * tileSize,
            dest.Y + definition.CollisionY * tileSize,
            definition.CollisionWidth * tileSize,
            definition.CollisionHeight * tileSize);
        Ui.FillRect(ctx, box, CollisionFill);
        Ui.Border(ctx, box, 2, CollisionLine);
    }
}
