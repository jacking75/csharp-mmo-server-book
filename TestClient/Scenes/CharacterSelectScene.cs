using Microsoft.Xna.Framework;
using TestClient.Core;
using TestClient.Model;
using TestClient.Rendering;

namespace TestClient.Scenes;

/// <summary>캐릭터 선택 씬. 항상 3개 슬롯을 보여주며 빈 슬롯은 "미 생성"으로 표시한다.</summary>
public sealed class CharacterSelectScene : SceneBase
{
    private int _selected;

    public CharacterSelectScene(GameContext ctx) : base(ctx) { }

    public override void Enter() => _selected = 0;

    /// <summary>선택된 슬롯의 캐릭터. 빈("미 생성") 슬롯이면 null.</summary>
    private Character Selected =>
        _selected < Ctx.Store.Characters.Count ? Ctx.Store.Characters[_selected] : null;

    public override void Update(GameTime gameTime)
    {
        for (int i = 0; i < CharacterStore.MaxCharacters; i++)
        {
            if (CardRect(i).Contains(Ctx.Input.MousePosition) && Ctx.Input.LeftClicked)
                _selected = i;
        }

        if (Ctx.Input.LeftClicked)
        {
            if (!Ctx.Store.IsFull && CreateBtn.Contains(Ctx.Input.MousePosition))
                Ctx.Scenes.Change(new CharacterCreateScene(Ctx));
            else if (Selected != null && DeleteBtn.Contains(Ctx.Input.MousePosition))
            {
                Ctx.Store.Remove(Selected);
                _selected = 0;
            }
            else if (Selected != null && EnterBtn.Contains(Ctx.Input.MousePosition))
                Ctx.Scenes.Change(new FieldScene(Ctx, Selected));
        }
    }

    public override void Draw(GameTime gameTime)
    {
        var chars = Ctx.Store.Characters;
        Ui.Text(Ctx, $"캐릭터 선택  ({chars.Count}/{CharacterStore.MaxCharacters})",
            new Vector2(50, 40), Color.White);

        // 항상 3개 슬롯 표시. 캐릭터가 없는 슬롯은 "미 생성".
        for (int i = 0; i < CharacterStore.MaxCharacters; i++)
        {
            var card = CardRect(i);
            bool sel = i == _selected;
            bool filled = i < chars.Count;

            Ui.FillRect(Ctx, card, sel ? new Color(60, 80, 70) : new Color(45, 45, 60));
            Ui.Border(Ctx, card, 2, sel ? new Color(120, 220, 160) : new Color(90, 90, 110));

            if (filled)
            {
                var c = chars[i];
                Ui.Text(Ctx, c.Name, new Vector2(card.X + 20, card.Y + 16), Color.White);
                Ui.Text(Ctx, $"{GameInfo.Name(c.Gender)} / {GameInfo.Name(c.Class)}",
                    new Vector2(card.X + 20, card.Y + 52), new Color(180, 180, 200));
            }
            else
            {
                Ui.Text(Ctx, "미 생성", new Vector2(card.X + 20, card.Y + 34), new Color(120, 120, 135));
            }
        }

        // 우측 미리보기 박스: 둘레는 항상 표시. 캐릭터는 실제 캐릭터를 선택했을 때만 그린다.
        var preview = new Rectangle(950, 140, 575, 588);
        Ui.FillRect(Ctx, preview, new Color(30, 30, 42));
        Ui.Border(Ctx, preview, 2, new Color(90, 90, 110));
        if (Selected != null)
        {
            float scale = 1.6f;
            var pos = new Vector2(
                preview.X + (preview.Width - CharacterRenderer.CanvasWidth * scale) / 2f,
                preview.Y + 38);
            CharacterRenderer.Draw(Ctx, Selected, pos, scale);
        }

        // 하단 버튼
        Ui.DrawButton(Ctx, CreateBtn, "생성", enabled: !Ctx.Store.IsFull);
        Ui.DrawButton(Ctx, DeleteBtn, "삭제", enabled: Selected != null);
        Ui.DrawButton(Ctx, EnterBtn, "필드 입장", enabled: Selected != null);
    }

    private static Rectangle CardRect(int i) => new(50, 140 + i * 108, 850, 95);
    private static Rectangle CreateBtn => new(50, 800, 200, 65);
    private static Rectangle DeleteBtn => new(275, 800, 200, 65);
    private static Rectangle EnterBtn => new(1325, 800, 200, 65);
}
