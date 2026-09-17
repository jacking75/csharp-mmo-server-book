using Microsoft.Xna.Framework;
using TestClient.Core;
using TestClient.Model;
using TestClient.Rendering;

namespace TestClient.Scenes;

/// <summary>오프라인 외형 미리보기다. 온라인 장비 소유권과는 별개다.</summary>
public sealed class EquipmentScene : SceneBase
{
    private const int ColumnX = 540;
    private readonly Character _character;
    private Facing _facing = Facing.Down;
    private int _page;
    private const int PageSize = 10;

    public EquipmentScene(GameContext ctx, Character character) : base(ctx)
    {
        _character = character;
    }

    public override void Update(GameTime gameTime)
    {
        // 클릭은 반드시 Update 에서 처리한다(클릭 엣지 누락 방지).
        for (int i = 0; i < GameInfo.Slots.Length; i++)
        {
            var slot = GameInfo.Slots[i];
            for (int v = _page * PageSize; v < (_page + 1) * PageSize && v <= Ctx.Assets.VariantCount(GameInfo.TexturePrefix(slot)); v++)
            {
                if (Ui.Clicked(Ctx, ItemRect(i, v)))
                {
                    _character.Equipment[slot] = v;
                    Ctx.Store.Save();
                }
            }
        }

        for (int i = 0; i < 4; i++)
            if (Ui.Clicked(Ctx, new Rectangle(40 + i * 110, 610, 100, 38))) _facing = (Facing)i;
        for (int i = 0; i <= 4; i++)
            if (Ui.Clicked(Ctx, new Rectangle(40 + i * 88, 690, 80, 38))) { _character.HairStyle = i; Ctx.Store.Save(); }
        if (Ui.Clicked(Ctx, PrevBtn)) _page = System.Math.Max(0, _page - 1);
        if (Ui.Clicked(Ctx, NextBtn)) _page = System.Math.Min(Ctx.Assets.VariantCount("weapon") / PageSize, _page + 1);
        if (Ui.Clicked(Ctx, CatalogBtn)) Ctx.Scenes.Change(new WardrobeScene(Ctx));
        if (Ui.Clicked(Ctx, BackBtn))
            Ctx.Scenes.Change(new FieldScene(Ctx, _character));
    }

    public override void Draw(GameTime gameTime)
    {
        Ui.Text(Ctx, $"장비 - {_character.Name}", new Vector2(40, 30), Color.White);
        Ui.Text(Ctx, $"오프라인 외형 미리보기 · 온라인 획득과 별개다.  {_page + 1} 페이지",
            new Vector2(540, 60), new Color(180, 210, 190));

        // 좌측 미리보기
        var preview = new Rectangle(40, 90, 440, 500);
        Ui.NineSlice(Ctx, "ui_panel", preview);
        Ui.Border(Ctx, preview, 2, new Color(90, 90, 110));
        float scale = 1.4f;
        var pos = new Vector2(
            preview.X + (preview.Width - CharacterRenderer.CanvasWidth * scale) / 2f,
            preview.Y + 30);
        CharacterRenderer.Draw(Ctx, _character, pos, scale, Pose.Idle, _facing);
        for (int i = 0; i < 4; i++)
            Ui.DrawButton(Ctx, new Rectangle(40 + i * 110, 610, 100, 38), new[] { "정면", "뒷면", "왼쪽", "오른쪽" }[i], selected: _facing == (Facing)i);
        Ui.Text(Ctx, "머리 모양", new Vector2(40, 657), Color.Wheat);
        for (int i = 0; i <= 4; i++)
            Ui.DrawButton(Ctx, new Rectangle(40 + i * 88, 690, 80, 38), i == 0 ? "기본" : $"{i}", selected: _character.HairStyle == i);

        // 우측 슬롯별 교체 버튼
        for (int i = 0; i < GameInfo.Slots.Length; i++)
        {
            var slot = GameInfo.Slots[i];
            Ui.Text(Ctx, GameInfo.Name(slot), new Vector2(ColumnX, 90 + i * RowHeight), new Color(200, 200, 220));

            int current = _character.Equipment[slot];
            for (int v = _page * PageSize; v < (_page + 1) * PageSize && v <= Ctx.Assets.VariantCount(GameInfo.TexturePrefix(slot)); v++)
            {
                Ui.DrawButton(Ctx, ItemRect(i, v), v == 0 ? "없음" : $"{v}", selected: current == v);
            }
        }

        Ui.DrawButton(Ctx, BackBtn, "필드로 돌아가기");
        Ui.DrawButton(Ctx, PrevBtn, "이전 외형");
        Ui.DrawButton(Ctx, NextBtn, "다음 외형");
        Ui.DrawButton(Ctx, CatalogBtn, "신규 테마 도감");
    }

    private const int RowHeight = 80;
    private static Rectangle ItemRect(int slotIndex, int value)
        => new(ColumnX + value % PageSize * 80, 90 + slotIndex * RowHeight + 24, 72, 42);

    private static Rectangle BackBtn => new(ColumnX, 90 + GameInfo.Slots.Length * RowHeight + 10, 200, 52);
    private static Rectangle PrevBtn => new(770, 660, 150, 52);
    private static Rectangle NextBtn => new(935, 660, 150, 52);
    private static Rectangle CatalogBtn => new(1100, 660, 220, 52);
}
