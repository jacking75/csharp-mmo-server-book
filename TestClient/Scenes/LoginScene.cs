using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;
using TestClient.Core;
using TestClient.Networking;

namespace TestClient.Scenes;

public sealed class LoginScene : SceneBase
{
    private enum Field { Email, Password }
    private string _email = string.Empty;
    private string _password = string.Empty;
    private string _composition = string.Empty;
    private string _error = string.Empty;
    private Field _focus;
    private bool _previousTab;
    private CancellationTokenSource _cancellation;
    private Task<LoginAttempt> _pending;
    private long _generation;

    public LoginScene(GameContext ctx) : base(ctx) { }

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
        CompleteLogin();
        if (Ui.Clicked(Ctx, EmailBox)) _focus = Field.Email;
        else if (Ui.Clicked(Ctx, PasswordBox)) _focus = Field.Password;
        var tab = Keyboard.GetState().IsKeyDown(Keys.Tab);
        if (tab && !_previousTab) _focus = _focus == Field.Email ? Field.Password : Field.Email;
        _previousTab = tab;

        if (_pending is null && Ui.Clicked(Ctx, LoginButton))
        {
            if (Ctx.Store.ClientOnly) Ctx.Scenes.Change(new CharacterSelectScene(Ctx));
            else StartLogin();
        }
        else if (_pending is null && Ui.Clicked(Ctx, AccountCreateButton))
        {
            Ctx.Scenes.Change(new AccountCreateScene(Ctx));
        }
    }

    public override void Draw(GameTime gameTime)
    {
        Ui.TextCentered(Ctx, "MMORPG 테스트 클라이언트", new Rectangle(0, 170, Ctx.ScreenWidth, 40), Color.White);
        Ui.TextCentered(Ctx, Ctx.Store.ClientOnly ? "로컬 모드" : "온라인 모드", new Rectangle(0, 216, Ctx.ScreenWidth, 30), new Color(170, 170, 190));
        DrawField("이메일", EmailBox, _email, _focus == Field.Email, gameTime, false);
        DrawField("비밀번호", PasswordBox, _password, _focus == Field.Password, gameTime, true);
        Ui.DrawButton(Ctx, LoginButton, _pending is null ? "로그인" : "로그인 중", _pending is null);
        Ui.DrawButton(Ctx, AccountCreateButton, "새 계정 만들기", _pending is null);
        if (!string.IsNullOrEmpty(_error)) Ui.TextCentered(Ctx, _error, new Rectangle(0, 520, Ctx.ScreenWidth, 30), new Color(240, 130, 130));
    }

    private void StartLogin()
    {
        if (string.IsNullOrWhiteSpace(_email) || string.IsNullOrWhiteSpace(_password))
        {
            _error = "이메일과 비밀번호를 입력해야 한다.";
            return;
        }

        Ctx.Gateway.Disconnect();
        Ctx.Online.Reset();
        _generation = Ctx.Online.Generation;
        _error = string.Empty;
        _cancellation = new CancellationTokenSource();
        _pending = LoginAsync(_email, _password, _cancellation.Token);
    }

    private async Task<LoginAttempt> LoginAsync(string email, string password, CancellationToken cancellationToken)
    {
        var login = await Ctx.LoginApi.LoginAsync(email, password, cancellationToken);
        // 업데이트가 필요한 빌드는 "실패"가 아니라 안내다(X05). 받을 곳을 함께 보여 준다.
        if (login.ErrorCode == SharedProtocol.LoginApiErrorCode.ClientUpdateRequired)
            return LoginAttempt.Fail($"클라이언트 업데이트가 필요하다: {login.Value?.ClientUpdateUrl}");
        if (!login.IsSuccess || login.Value.AccountId <= 0 || string.IsNullOrWhiteSpace(login.Value.AuthToken))
            return LoginAttempt.Fail(login.IsSuccess ? "로그인 응답이 올바르지 않다." : login.Message);
        var worlds = await Ctx.LoginApi.GetWorldListAsync(login.Value.AccountId, login.Value.AuthToken, cancellationToken);
        return worlds.IsSuccess ? LoginAttempt.Success(login.Value, worlds.Value) : LoginAttempt.Fail(worlds.Message);
    }

    private void CompleteLogin()
    {
        if (_pending is null || !_pending.IsCompleted) return;
        var task = _pending;
        _pending = null;
        _cancellation?.Dispose();
        _cancellation = null;
        try
        {
            var result = task.GetAwaiter().GetResult();
            if (_generation != Ctx.Online.Generation) return;
            if (!result.IsSuccess) { _error = result.Message; return; }
            Ctx.Online.AccountId = result.Login.AccountId;
            Ctx.Online.AuthToken = result.Login.AuthToken;
            Ctx.Online.Worlds = result.Worlds.WorldList;
            Ctx.Online.State = OnlineConnectionState.CharacterSelection;
            _password = string.Empty;
            Ctx.Scenes.Change(new WorldSelectScene(Ctx));
        }
        catch { _error = "로그인 처리 중 오류가 발생했다."; }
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
    private Rectangle LoginButton => new(Ctx.ScreenWidth / 2 - 228, 450, 220, 56);
    private Rectangle AccountCreateButton => new(Ctx.ScreenWidth / 2 + 8, 450, 220, 56);

    private sealed record LoginAttempt(bool IsSuccess, string Message, LoginResponse Login, WorldListResponse Worlds)
    {
        public static LoginAttempt Success(LoginResponse login, WorldListResponse worlds) => new(true, string.Empty, login, worlds);
        public static LoginAttempt Fail(string message) => new(false, message, null, null);
    }
}
