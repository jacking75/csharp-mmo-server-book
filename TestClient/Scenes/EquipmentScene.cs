using Microsoft.Xna.Framework;
using TestClient.Core;
using TestClient.Model;
using TestClient.Rendering;

namespace TestClient.Scenes;

/// <summary>인벤토리/장비 씬. 5개 슬롯의 장비를 교체하고 실시간으로 미리본다.</summary>
public sealed class EquipmentScene : SceneBase
{
    private const int ColumnX = 540;
    private readonly Character _character;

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
            for (int v = 0; v <= GameInfo.ItemsPerSlot; v++)
            {
                if (Ui.Clicked(Ctx, ItemRect(i, v)))
                {
                    _character.Equipment[slot] = v;
                    Ctx.Store.Save();
                }
            }
        }

        if (Ui.Clicked(Ctx, BackBtn))
            Ctx.Scenes.Change(new FieldScene(Ctx, _character));
    }

    public override void Draw(GameTime gameTime)
    {
        Ui.Text(Ctx, $"장비 - {_character.Name}", new Vector2(40, 30), Color.White);
        Ui.Text(Ctx, "오른쪽 버튼을 누르면 왼쪽 캐릭터에 즉시 반영됩니다.",
            new Vector2(540, 70), new Color(180, 210, 190));

        // 좌측 미리보기
        var preview = new Rectangle(40, 90, 440, 500);
        Ui.FillRect(Ctx, preview, new Color(30, 30, 42));
        Ui.Border(Ctx, preview, 2, new Color(90, 90, 110));
        float scale = 1.4f;
        var pos = new Vector2(
            preview.X + (preview.Width - CharacterRenderer.CanvasWidth * scale) / 2f,
            preview.Y + 30);
        CharacterRenderer.Draw(Ctx, _character, pos, scale);

        // 우측 슬롯별 교체 버튼
        for (int i = 0; i < GameInfo.Slots.Length; i++)
        {
            var slot = GameInfo.Slots[i];
            Ui.Text(Ctx, GameInfo.Name(slot), new Vector2(ColumnX, 90 + i * RowHeight), new Color(200, 200, 220));

            int current = _character.Equipment[slot];
            for (int v = 0; v <= GameInfo.ItemsPerSlot; v++) // 없음(0) + 1..3
            {
                Ui.DrawButton(Ctx, ItemRect(i, v), GameInfo.EquipmentVariantName(v), selected: current == v);
            }
        }

        Ui.DrawButton(Ctx, BackBtn, "필드로 돌아가기");
    }

    private const int RowHeight = 80;
    private static Rectangle ItemRect(int slotIndex, int value)
        => new(ColumnX + value * 125, 90 + slotIndex * RowHeight + 24, 115, 42);

    private static Rectangle BackBtn => new(ColumnX, 90 + GameInfo.Slots.Length * RowHeight + 10, 200, 52);
}
