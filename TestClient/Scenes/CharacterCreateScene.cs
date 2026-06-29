using Microsoft.Xna.Framework;
using TestClient.Core;
using TestClient.Model;
using TestClient.Rendering;

namespace TestClient.Scenes;

/// <summary>캐릭터 생성 씬. 성별/클래스 선택과 이름 입력, 실시간 미리보기를 제공한다.</summary>
public sealed class CharacterCreateScene : SceneBase
{
    private Gender _gender = Gender.Male;
    private CharacterClass _class = CharacterClass.Warrior;
    private string _name = "";
    private string _composition = ""; // IME 조합 중(미완성) 글자

    public CharacterCreateScene(GameContext ctx) : base(ctx) { }

    public override void Enter()
    {
        Ctx.Window.TextInput += OnTextInput;          // 영문/숫자/백스페이스
        Ctx.Ime.CharComposed += OnChar;               // IME 조합 완성(한글 등)
        Ctx.Ime.CompositionChanged += OnComposition;  // IME 조합 중 표시
    }

    public override void Leave()
    {
        Ctx.Window.TextInput -= OnTextInput;
        Ctx.Ime.CharComposed -= OnChar;
        Ctx.Ime.CompositionChanged -= OnComposition;
    }

    private void OnComposition(string s) => _composition = s;

    private void OnTextInput(object sender, TextInputEventArgs e) => OnChar(e.Character);

    private void OnChar(char c)
    {
        if (c == '\b')
        {
            if (_name.Length > 0)
                _name = _name[..^1];
        }
        else if (!char.IsControl(c) && _name.Length < 12 && Ctx.Font.Characters.Contains(c))
        {
            _name += c;
        }
    }

    public override void Update(GameTime gameTime)
    {
        // 클릭은 반드시 Update 에서 처리한다(클릭 엣지 누락 방지).
        for (int i = 0; i < GameInfo.Genders.Length; i++)
            if (Ui.Clicked(Ctx, GenderRect(i)))
                _gender = GameInfo.Genders[i];

        for (int i = 0; i < GameInfo.Classes.Length; i++)
            if (Ui.Clicked(Ctx, ClassRect(i)))
                _class = GameInfo.Classes[i];

        if (Ui.Clicked(Ctx, CreateBtn))
            Confirm();
        else if (Ui.Clicked(Ctx, CancelBtn))
            Ctx.Scenes.Change(new CharacterSelectScene(Ctx));
    }

    public override void Draw(GameTime gameTime)
    {
        Ui.Text(Ctx, "캐릭터 생성", new Vector2(50, 40), Color.White);

        // 성별 선택
        Ui.Text(Ctx, "성별", new Vector2(50, 140), new Color(190, 190, 210));
        for (int i = 0; i < GameInfo.Genders.Length; i++)
            Ui.DrawButton(Ctx, GenderRect(i), GameInfo.Name(GameInfo.Genders[i]), selected: _gender == GameInfo.Genders[i]);

        // 클래스 선택
        Ui.Text(Ctx, "클래스", new Vector2(50, 275), new Color(190, 190, 210));
        for (int i = 0; i < GameInfo.Classes.Length; i++)
            Ui.DrawButton(Ctx, ClassRect(i), GameInfo.Name(GameInfo.Classes[i]), selected: _class == GameInfo.Classes[i]);

        // 이름 입력 (라벨과 겹치지 않도록 입력칸을 아래로 내림). 이 씬에서는 항상 입력 활성.
        Ui.Text(Ctx, "이름 (키보드 입력, 미입력 시 자동)", new Vector2(50, 412), new Color(190, 190, 210));
        Ui.DrawTextField(Ctx, new Rectangle(50, 465, 412, 55), _name + _composition, focused: true, gameTime);

        // 미리보기 (성별 + 클래스 기본 장비로 외형이 클래스별로 다르게 보인다)
        var preview = new Rectangle(875, 140, 575, 588);
        Ui.FillRect(Ctx, preview, new Color(30, 30, 42));
        Ui.Border(Ctx, preview, 2, new Color(90, 90, 110));
        var previewChar = Character.Create("", _gender, _class);
        float scale = 1.6f;
        var pos = new Vector2(
            preview.X + (preview.Width - CharacterRenderer.CanvasWidth * scale) / 2f,
            preview.Y + 38);
        CharacterRenderer.Draw(Ctx, previewChar, pos, scale);
        Ui.TextCentered(Ctx, $"{GameInfo.Name(_gender)} {GameInfo.Name(_class)}",
            new Rectangle(preview.X, preview.Bottom - 62, preview.Width, 38), Color.White);

        // 하단 버튼
        Ui.DrawButton(Ctx, CreateBtn, "생성");
        Ui.DrawButton(Ctx, CancelBtn, "취소");
    }

    private static Rectangle GenderRect(int i) => new(50 + i * 212, 175, 200, 65);
    private static Rectangle ClassRect(int i) => new(50 + i * 212, 312, 200, 65);
    private static Rectangle CreateBtn => new(50, 800, 200, 65);
    private static Rectangle CancelBtn => new(275, 800, 200, 65);

    private void Confirm()
    {
        string name = _name.Trim();
        if (name.Length == 0)
            name = GameInfo.Name(_class) + (Ctx.Store.Characters.Count + 1);

        Ctx.Store.Add(Character.Create(name, _gender, _class));
        Ctx.Scenes.Change(new CharacterSelectScene(Ctx));
    }
}
