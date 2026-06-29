using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;
using TestClient.Core;

namespace TestClient.Scenes;

/// <summary>로그인 씬. 서버 미연동이라 입력값은 검증 없이 버튼을 누르면 캐릭터 선택으로 넘어간다.</summary>
public sealed class LoginScene : SceneBase
{
    private enum Field { None, Id, Password }

    private string _id = "";
    private string _password = "";
    private string _composition = ""; // IME 조합 중(미완성) 글자
    private Field _focus = Field.Id;
    private bool _prevTab;

    public LoginScene(GameContext ctx) : base(ctx) { }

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
        if (_focus == Field.Id)
            _id = Edit(_id, c);
        else if (_focus == Field.Password)
            _password = Edit(_password, c);
    }

    // 한 글자 입력/삭제를 적용한 새 문자열을 돌려준다.
    private string Edit(string s, char c)
    {
        if (c == '\b')
            return s.Length > 0 ? s[..^1] : s;
        if (!char.IsControl(c) && s.Length < 16 && Ctx.Font.Characters.Contains(c))
            return s + c;
        return s;
    }

    public override void Update(GameTime gameTime)
    {
        // 입력칸을 클릭하면 그 칸으로 포커스를 옮긴다.
        if (Ui.Clicked(Ctx, IdBox)) _focus = Field.Id;
        else if (Ui.Clicked(Ctx, PwBox)) _focus = Field.Password;

        // Tab 키로 아이디 ↔ 비밀번호 포커스를 토글한다(눌린 순간만).
        bool tab = Keyboard.GetState().IsKeyDown(Keys.Tab);
        if (tab && !_prevTab)
            _focus = _focus == Field.Id ? Field.Password : Field.Id;
        _prevTab = tab;

        if (Ui.Clicked(Ctx, LoginBtn))
            Ctx.Scenes.Change(new CharacterSelectScene(Ctx));
        else if (Ui.Clicked(Ctx, CreateAccountBtn))
            Ctx.Scenes.Change(new AccountCreateScene(Ctx));
    }

    public override void Draw(GameTime gameTime)
    {
        Ui.TextCentered(Ctx, "MMORPG 테스트 클라이언트",
            new Rectangle(0, 170, Ctx.ScreenWidth, 40), Color.White);
        Ui.TextCentered(Ctx, "(서버 미연동 테스트 빌드)",
            new Rectangle(0, 216, Ctx.ScreenWidth, 30), new Color(170, 170, 190));

        DrawField("아이디", IdBox, _id, _focus == Field.Id, gameTime, mask: false);
        DrawField("비밀번호", PwBox, _password, _focus == Field.Password, gameTime, mask: true);

        Ui.DrawButton(Ctx, LoginBtn, "로그인");
        Ui.DrawButton(Ctx, CreateAccountBtn, "새 계정 만들기");
    }

    private void DrawField(string label, Rectangle box, string text, bool focused, GameTime time, bool mask)
    {
        Ui.Text(Ctx, label, new Vector2(box.X - 130, box.Y + 7), new Color(180, 180, 200));
        // 조합 중 글자는 포커스된 칸에만 커서 앞에 덧붙여 보여준다.
        string shown = focused ? text + _composition : text;
        Ui.DrawTextField(Ctx, box, shown, focused, time, mask);
    }

    private Rectangle IdBox => new(Ctx.ScreenWidth / 2 - 50, 300, 240, 40);
    private Rectangle PwBox => new(Ctx.ScreenWidth / 2 - 50, 352, 240, 40);
    private Rectangle LoginBtn => new(Ctx.ScreenWidth / 2 - 228, 450, 220, 56);
    private Rectangle CreateAccountBtn => new(Ctx.ScreenWidth / 2 + 8, 450, 220, 56);
}
