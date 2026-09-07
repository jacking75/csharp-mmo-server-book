using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Xna.Framework;
using TestClient.Core;
using TestClient.Networking;

namespace TestClient.Scenes;

public sealed class OnlineCharacterCreateScene : SceneBase
{
    private string _name = string.Empty;
    private string _composition = string.Empty;
    private string _message = string.Empty;
    private CancellationTokenSource _cancellation;
    private Task _pending;

    public OnlineCharacterCreateScene(GameContext ctx) : base(ctx) { }
    public override void Enter()
    {
        Ctx.Window.TextInput += OnTextInput; Ctx.Ime.CharComposed += OnChar; Ctx.Ime.CompositionChanged += OnComposition;
        Start(async token =>
        {
            var response = await Ctx.LoginApi.GetCharacterCreationDefaultsAsync(Ctx.Online.AccountId, Ctx.Online.AuthToken, token);
            if (!response.IsSuccess || response.Value.Defaults is null) throw new InvalidOperationException(response.IsSuccess ? "기본 외형을 불러오지 못했습니다." : response.Message);
            Ctx.Online.CreationDefaults = response.Value.Defaults;
        });
    }
    public override void Leave()
    {
        Ctx.Window.TextInput -= OnTextInput; Ctx.Ime.CharComposed -= OnChar; Ctx.Ime.CompositionChanged -= OnComposition;
        _cancellation?.Cancel(); _cancellation?.Dispose();
    }
    public override void Update(GameTime gameTime)
    {
        if (_pending is null && Ui.Clicked(Ctx, CreateButton) && Ctx.Online.CreationDefaults is not null) Create();
        if (_pending is null && Ui.Clicked(Ctx, CancelButton)) Ctx.Scenes.Change(new OnlineCharacterSelectScene(Ctx));
    }
    public override void Draw(GameTime gameTime)
    {
        Ui.Text(Ctx, "온라인 캐릭터 생성", new Vector2(50, 40), Color.White);
        Ui.Text(Ctx, "이름", new Vector2(50, 130), new Color(190, 190, 210));
        Ui.DrawTextField(Ctx, new Rectangle(50, 170, 450, 55), _name + _composition, true, gameTime);
        Ui.Text(Ctx, "서버 기본 외형으로 생성합니다.", new Vector2(50, 260), new Color(190, 190, 210));
        Ui.DrawButton(Ctx, CreateButton, _pending is null ? "생성" : "처리 중", _pending is null && Ctx.Online.CreationDefaults is not null);
        Ui.DrawButton(Ctx, CancelButton, "취소", _pending is null);
        if (!string.IsNullOrEmpty(_message)) Ui.Text(Ctx, _message, new Vector2(50, 700), new Color(240, 150, 150));
    }
    private void OnComposition(string value) => _composition = value;
    private void OnTextInput(object sender, TextInputEventArgs value) => OnChar(value.Character);
    private void OnChar(char value)
    {
        if (value == '\b') { if (_name.Length > 0) _name = _name[..^1]; }
        else if (!char.IsControl(value) && _name.Length < 12 && Ctx.Font.Characters.Contains(value)) _name += value;
    }
    private void Create() => Start(async token =>
    {
        var value = Ctx.Online.CreationDefaults;
        var info = new CharacterCreationInfo { Nickname = _name.Trim(), Eye = value.Eye, HairStyle = value.HairStyle, Mustache = value.Mustache, Cloak = value.Cloak, Pants = value.Pants, Dress = value.Dress, Armor = value.Armor, Helmet = value.Helmet };
        var create = await Ctx.LoginApi.CreateCharacterAsync(Ctx.Online.AccountId, Ctx.Online.AuthToken, Ctx.Online.SelectedWorldId!.Value, info, token);
        if (!create.IsSuccess) throw new InvalidOperationException(create.Message);
        var list = await Ctx.LoginApi.GetCharacterListAsync(Ctx.Online.AccountId, Ctx.Online.AuthToken, Ctx.Online.SelectedWorldId!.Value, token);
        if (!list.IsSuccess) throw new InvalidOperationException("생성은 완료됐지만 목록을 다시 불러오지 못했습니다.");
        Ctx.Online.Characters = list.Value.CharacterInfoList; Ctx.Scenes.Change(new OnlineCharacterSelectScene(Ctx));
    });
    private void Start(Func<CancellationToken, Task> action)
    { _message = string.Empty; _cancellation = new CancellationTokenSource(); _pending = RunAsync(action, _cancellation.Token); }
    private async Task RunAsync(Func<CancellationToken, Task> action, CancellationToken token)
    {
        try { await action(token); } catch (Exception exception) { _message = exception.Message; }
        finally { _cancellation?.Dispose(); _cancellation = null; _pending = null; }
    }
    private static Rectangle CreateButton => new(50, 800, 200, 65);
    private static Rectangle CancelButton => new(275, 800, 200, 65);
}
