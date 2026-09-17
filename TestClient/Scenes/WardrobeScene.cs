using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using Microsoft.Xna.Framework;
using TestClient.Core;
using TestClient.Model;
using TestClient.Rendering;

namespace TestClient.Scenes;

/// <summary>제작 원본과 같은 테마 목록을 실제 페이퍼돌 렌더러로 보여 준다.</summary>
public sealed class WardrobeScene : SceneBase
{
    private readonly Theme[] _themes;
    private readonly Weapon[] _weapons;
    private readonly bool _showWeapons;
    private Facing _facing;
    private sealed record Theme(int Variant, string Name, int Level, bool Shop);
    private sealed record Weapon(int Variant, string Name);

    public WardrobeScene(GameContext ctx, Facing facing = Facing.Down, bool showWeapons = false) : base(ctx)
    {
        _facing = facing;
        _showWeapons = showWeapons;
        using var source = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Assets", "wardrobe-design.json")));
        _themes = source.RootElement.GetProperty("Themes").EnumerateArray().Select(t => new Theme(
            t.GetProperty("Variant").GetInt32(), t.GetProperty("Name").GetString(), t.GetProperty("Level").GetInt32(), t.GetProperty("Shop").GetBoolean())).ToArray();
        _weapons = source.RootElement.GetProperty("Themes").EnumerateArray().Select(t => new Weapon(t.GetProperty("Variant").GetInt32() + 3, t.GetProperty("WeaponName").GetString()))
            .Concat(source.RootElement.GetProperty("ExtraWeapons").EnumerateArray().Select(w => new Weapon(w.GetProperty("Variant").GetInt32(), w.GetProperty("Name").GetString()))).ToArray();
    }

    public override void Update(GameTime gameTime)
    {
        for (int i = 0; i < 4; i++) if (Ui.Clicked(Ctx, new Rectangle(770 + i * 140, 20, 125, 38))) _facing = (Facing)i;
        if (Ui.Clicked(Ctx, new Rectangle(1340, 20, 220, 38)))
            Ctx.Scenes.Change(new EquipmentScene(Ctx, Character.Create("외형 검수", Gender.Female, CharacterClass.Warrior)));
        if (Ui.Clicked(Ctx, new Rectangle(1340, 852, 220, 36))) Ctx.Scenes.Change(new WardrobeScene(Ctx, _facing, !_showWeapons));
    }

    public override void Draw(GameTime gameTime)
    {
        Ui.Text(Ctx, "원정 의상실 · 신규 테마 16종 / 무기·장비 총 180종", new Vector2(24, 27), Color.Wheat);
        for (int i = 0; i < 4; i++) Ui.DrawButton(Ctx, new Rectangle(770 + i * 140, 20, 125, 38), new[] { "정면", "뒷면", "왼쪽", "오른쪽" }[i], selected: _facing == (Facing)i);
        Ui.DrawButton(Ctx, new Rectangle(1340, 20, 220, 38), "개별 외형 선택");
        Ui.DrawButton(Ctx, new Rectangle(1340, 852, 220, 36), _showWeapons ? "복장 도감" : "신규 무기 도감");
        if (_showWeapons)
        {
            for (int i = 0; i < _weapons.Length; i++)
            {
                var w = _weapons[i];
                int x = 18 + i % 5 * 316, y = 77 + i / 5 * 153;
                Ui.NineSlice(Ctx, "ui_panel", new Rectangle(x, y, 304, 141));
                Ctx.Assets.Draw(Ctx.SpriteBatch, $"icon_item_{2500 + w.Variant}", new Rectangle(x + 5, y + 9, 100, 100));
                Ui.Text(Ctx, w.Name, new Vector2(x + 110, y + 37), Color.Wheat);
                Ui.Text(Ctx, $"무기 외형 {w.Variant}", new Vector2(x + 110, y + 76), Color.White);
            }
            return;
        }
        for (int i = 0; i < _themes.Length; i++)
        {
            var t = _themes[i];
            int x = 16 + i % 4 * 394, y = 76 + i / 4 * 193;
            Ui.NineSlice(Ctx, "ui_panel", new Rectangle(x, y, 382, 181));
            foreach (var gender in GameInfo.Genders)
            {
                var ch = Character.Create(t.Name, gender, (CharacterClass)(i % 3));
                ch.HairStyle = i % 4 + 1;
                foreach (var slot in GameInfo.Slots) ch.Equipment[slot] = slot == EquipSlot.Weapon ? t.Variant + 3 : t.Variant;
                CharacterRenderer.Draw(Ctx, ch, new Vector2(x + 8 + (int)gender * 94, y + 13), .47f, Pose.Idle, _facing);
            }
            Ui.Text(Ctx, t.Name, new Vector2(x + 198, y + 23), Color.Wheat);
            Ui.Text(Ctx, $"Lv.{t.Level} · 외형 {t.Variant}", new Vector2(x + 198, y + 57), Color.White);
            Ui.Text(Ctx, t.Shop ? "대장장이 판매" : "귀속 사냥 보상", new Vector2(x + 198, y + 87), new Color(157, 201, 190));
            Ctx.Assets.Draw(Ctx.SpriteBatch, $"icon_accessory_{t.Variant}", new Rectangle(x + 202, y + 120, 44, 44));
            Ctx.Assets.Draw(Ctx.SpriteBatch, $"icon_gem_{t.Variant}", new Rectangle(x + 253, y + 120, 44, 44));
            Ctx.Assets.Draw(Ctx.SpriteBatch, $"icon_item_{2503 + t.Variant}", new Rectangle(x + 304, y + 120, 44, 44));
        }
        Ui.Text(Ctx, "남녀 공용 본 정렬 · 방어구 24종씩 · 무기 36종 · 장신구/보석 24종씩 · 세트 효과 없는 외형 조합이다.", new Vector2(25, 865), new Color(178, 191, 210));
    }
}
