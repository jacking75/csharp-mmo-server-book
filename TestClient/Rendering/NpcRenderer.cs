using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using TestClient.Core;
using TestClient.Networking;

namespace TestClient.Rendering;

public sealed record NpcVisual(string Name, string Prefix, bool HasBack, bool HasSide, bool Stationary);

public static class NpcRenderer
{
    // 이름은 npc_type.csv와 대응하는 제작 메타데이터다. 서버 ID를 추측하지 않는다.
    private static readonly Dictionary<int, NpcVisual> Visuals = JsonSerializer.Deserialize<Dictionary<int, NpcVisual>>(
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Assets", "npc-visuals.json")));

    public static string Key(OnlineNpcView npc, string state)
    {
        if (!Visuals.TryGetValue(npc.NpcTypeId, out var visual)) return null;
        bool side = npc.Facing < 32 || npc.Facing >= 224 || npc.Facing is >= 96 and < 160;
        string direction = side && visual.HasSide ? "side" : npc.Facing is >= 160 and < 224 && visual.HasBack ? "back" : "front";
        if (visual.Stationary && state is "walk" or "attack") state = "idle";
        return $"{visual.Prefix}_{direction}_{state}";
    }

    public static void Draw(GameContext ctx, OnlineNpcView npc, Vector2 feet, float time)
    {
        string state = npc.Hp <= 0 ? "death" : npc.HitAge < .17f ? "hit" : npc.AttackAge < .4f ? "attack" : npc.Moving ? "walk" : "idle";
        string key = Key(npc, state);
        if (key is null)
        {
            ctx.Assets.Draw(ctx.SpriteBatch, "icon_item_1001", new Rectangle((int)feet.X - 24, (int)feet.Y - 48, 48, 48));
            NameTagRenderer.Draw(ctx, $"알 수 없는 NPC {npc.NpcTypeId}", feet - new Vector2(0, 58), npc.Hp, npc.MaxHp, Color.Gray);
            return;
        }
        var sheet = ctx.Assets.Sheet(key);
        var body = new Rectangle((int)feet.X - sheet.FrameWidth / 2, (int)feet.Y - sheet.FrameHeight, sheet.FrameWidth, sheet.FrameHeight);
        Ui.FillEllipse(ctx, new Rectangle((int)feet.X - sheet.FrameWidth / 3, (int)feet.Y - 8, sheet.FrameWidth * 2 / 3, 10), Color.Black * .25f);
        ctx.Assets.Draw(ctx.SpriteBatch, key, body, state == "hit" ? npc.HitAge : state == "attack" ? npc.AttackAge : npc.Age,
            loop: state is "idle" or "walk", effects: npc.Facing is >= 96 and < 160 ? SpriteEffects.FlipHorizontally : SpriteEffects.None);
        NameTagRenderer.Draw(ctx, Visuals[npc.NpcTypeId].Name, new Vector2(feet.X, body.Y - 8), npc.Hp, npc.MaxHp, new Color(255, 214, 120));
    }
}
