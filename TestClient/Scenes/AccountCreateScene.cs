using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;
using TestClient.Core;
using TestClient.Networking;

namespace TestClient.Scenes;

public sealed class AccountCreateScene : SceneBase
{
    private enum Field { Email, Password }
    private string _email = string.Empty;
    private string _password = string.Empty;
    private string _composition = string.Empty;
    private string _message = string.Empty;
    private Field _focus;
    private bool _previousTab;
    private CancellationTokenSource _cancellation;
    private Task<ApiCall<EmptyResponse>> _pending;

    public AccountCreateScene(GameContext ctx) : base(ctx) { }

    public override void Enter()
    {
        Ctx.Window.TextInput += OnTextInput;
        Ctx.Ime.CharComposed += OnChar;
        Ctx.Ime.CompositionChanged += OnComposition;
    }

    public override void Leave()
    {
        _cancellation?.Cancel();
        _cancellation?.Dispose();
        Ctx.Window.TextInput -= OnTextInput;
        Ctx.Ime.CharComposed -= OnChar;
        Ctx.Ime.CompositionChanged -= OnComposition;
    }

    public override void Update(GameTime gameTime)
    {
        CompleteCreate();
        if (Ui.Clicked(Ctx, EmailBox)) _focus = Field.Email;
        else if (Ui.Clicked(Ctx, PasswordBox)) _focus = Field.Password;
        var tab = Keyboard.GetState().IsKeyDown(Keys.Tab);
        if (tab && !_previousTab) _focus = _focus == Field.Email ? Field.Password : Field.Email;
        _previousTab = tab;

        if (_pending is null && Ui.Clicked(Ctx, CreateButton))
        {
            if (Ctx.Store.ClientOnly)
            {
                Ctx.Scenes.Change(new LoginScene(Ctx));
            }
            else if (string.IsNullOrWhiteSpace(_email) || string.IsNullOrWhiteSpace(_password))
            {
                _message = "이메일과 비밀번호를 입력해야 한다.";
            }
            else
            {
                _message = string.Empty;
                _cancellation = new CancellationTokenSource();
                _pending = Ctx.LoginApi.CreateAccountAsync(_email, _password, _cancellation.Token);
            }
        }
        else if (_pending is null && Ui.Clicked(Ctx, CancelButton))
        {
            Ctx.Scenes.Change(new LoginScene(Ctx));
        }
    }

    public override void Draw(GameTime gameTime)
    {
        Ui.TextCentered(Ctx, "새 계정 만들기", new Rectangle(0, 170, Ctx.ScreenWidth, 40), Color.White);
        DrawField("이메일", EmailBox, _email, _focus == Field.Email, gameTime, false);
        DrawField("비밀번호", PasswordBox, _password, _focus == Field.Password, gameTime, true);
        Ui.DrawButton(Ctx, CreateButton, _pending is null ? "생성" : "생성 중", _pending is null);
        Ui.DrawButton(Ctx, CancelButton, "취소", _pending is null);
        if (!string.IsNullOrEmpty(_message)) Ui.TextCentered(Ctx, _message, new Rectangle(0, 520, Ctx.ScreenWidth, 30), new Color(240, 130, 130));
    }

    private void CompleteCreate()
    {
        if (_pending is null || !_pending.IsCompleted) return;
        var task = _pending;
        _pending = null;
        _cancellation?.Dispose();
        _cancellation = null;
        try
        {
            var result = task.GetAwaiter().GetResult();
            if (result.IsSuccess) Ctx.Scenes.Change(new LoginScene(Ctx));
            else _message = result.Message;
        }
        catch { _message = "계정 생성 중 오류가 발생했다."; }
    }

    private void OnComposition(string text) => _composition = text;
    private void OnTextInput(object sender, TextInputEventArgs e) => OnChar(e.Character);
    private void OnChar(char character)
    {
        var target = _focus == Field.Email ? _email : _password;
        if (character == '\b') target = target.Length == 0 ? target : target[..^1];
        else if (!char.IsControl(character) && target.Length < 50 && Ctx.Font.Characters.Contains(character)) target += character;
        if (_focus == Field.Email) _email = target; else _password = target;
    }

    private void DrawField(string label, Rectangle box, string text, bool focused, GameTime time, bool mask)
    {
        Ui.Text(Ctx, label, new Vector2(box.X - 130, box.Y + 7), new Color(180, 180, 200));
        Ui.DrawTextField(Ctx, box, focused ? text + _composition : text, focused, time, mask);
    }

    private Rectangle EmailBox => new(Ctx.ScreenWidth / 2 - 50, 300, 240, 40);
    private Rectangle PasswordBox => new(Ctx.ScreenWidth / 2 - 50, 352, 240, 40);
    private Rectangle CreateButton => new(Ctx.ScreenWidth / 2 - 208, 450, 200, 56);
    private Rectangle CancelButton => new(Ctx.ScreenWidth / 2 + 8, 450, 200, 56);
}
