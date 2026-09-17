using System;
using Microsoft.Xna.Framework;
using TestClient.Core;
using TestClient.Model;
using TestClient.Rendering;
using TestClient.Networking;
using SharedProtocol;

namespace TestClient.Scenes;

/// <summary>서버 없이 어셋과 본 정렬·시트 로더를 실제 게임 렌더러로 검수한다.</summary>
public sealed class AssetPreviewScene(GameContext ctx) : SceneBase(ctx)
{
    public override void Update(GameTime gameTime) { }

    public override void Draw(GameTime gameTime)
    {
        float time = (float)gameTime.TotalGameTime.TotalSeconds;
        for (int y = 0; y < 15; y++) for (int x = 0; x < 25; x++)
            Ctx.Assets.Draw(Ctx.SpriteBatch, $"tile_grass_{(x * 7 + y * 11) % 4 + 1}", new Rectangle(x * 64, y * 64, 64, 64));
        Ui.NineSlice(Ctx, "ui_panel", new Rectangle(16, 12, 1568, 65));
        Ui.Text(Ctx, "모험가의 어셋 도감  /  게임 렌더러 검수", new Vector2(40, 30), Color.Wheat);
        Ctx.Assets.Draw(Ctx.SpriteBatch, "obj_house_1", new Rectangle(26, 94, 256, 256));
        Ctx.Assets.Draw(Ctx.SpriteBatch, "obj_tree_2", new Rectangle(300, 95, 128, 192));
        Ctx.Assets.Draw(Ctx.SpriteBatch, "obj_well", new Rectangle(310, 301, 128, 128));
        Ctx.Assets.Draw(Ctx.SpriteBatch, "obj_campfire", new Rectangle(184, 351, 64, 64), time);
        string[] monsters = { "slime", "wild_dog", "training_dummy", "golem", "bat", "goblin", "ogre" };
        for (int i = 0; i < monsters.Length; i++)
        {
            string key = $"npc_{monsters[i]}_front_idle";
            var sheet = Ctx.Assets.Sheet(key);
            int x = 495 + i * 145;
            if (i < 3)
            {
                var npc = new OnlineNpcView(new NpcEnterData { NpcId = i + 1, NpcTypeId = i + 1, Facing = 64, Hp = 30, MaxHp = 30 });
                npc.Interpolate(time);
                NpcRenderer.Draw(Ctx, npc, new Vector2(x, 302), time);
                continue;
            }
            Ctx.Assets.Draw(Ctx.SpriteBatch, key, new Rectangle(x - sheet.FrameWidth / 2, 302 - sheet.FrameHeight, sheet.FrameWidth, sheet.FrameHeight), time);
        }
        for (int i = 0; i < 8; i++)
        {
            var ch = Character.Create("검수", (Gender)(i % 2), (CharacterClass)(i % 3));
            ch.HairStyle = i % 4 + 1;
            foreach (var slot in new[] { EquipSlot.Hat, EquipSlot.Top, EquipSlot.Bottom, EquipSlot.Shield }) ch.Equipment[slot] = i + 1;
            ch.Equipment[EquipSlot.Weapon] = i + 4;
            float progress = time % 1;
            var pose = i % 3 == 0 ? Pose.Attack(progress) : i % 3 == 1 ? Pose.Cast(progress) : Pose.Hit(progress);
            CharacterRenderer.Draw(Ctx, ch, new Vector2(455 + i * 137, 375), .6f, pose, (Facing)(i % 4));
        }
        Ui.NineSlice(Ctx, "ui_panel", new Rectangle(22, 603, 1555, 277));
        int[] skills = { 1001, 1002, 1003, 2001, 2002, 2003, 3001, 3002, 9001, 9002 };
        for (int i = 0; i < skills.Length; i++) Ctx.Assets.Draw(Ctx.SpriteBatch, $"icon_skill_{skills[i]}", new Rectangle(42 + i * 78, 623, 64, 64));
        for (int i = 1; i <= 8; i++)
        {
            Ctx.Assets.Draw(Ctx.SpriteBatch, $"icon_gem_{i}", new Rectangle(45 + i * 77, 711, 52, 52));
            Ctx.Assets.Draw(Ctx.SpriteBatch, $"icon_accessory_{i}", new Rectangle(45 + i * 77, 795, 52, 52));
        }
        string[] effects = { "fx_smash", "fx_heal", "fx_fireball_hit", "fx_guard", "fx_focus", "fx_portal" };
        for (int i = 0; i < effects.Length; i++)
        {
            var sheet = Ctx.Assets.Sheet(effects[i]);
            Ctx.Assets.Draw(Ctx.SpriteBatch, effects[i], new Rectangle(880 + i % 3 * 225, 620 + i / 3 * 125, sheet.FrameWidth, sheet.FrameHeight), time);
        }
    }
}
