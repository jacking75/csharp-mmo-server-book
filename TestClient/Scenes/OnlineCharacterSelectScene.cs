using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Xna.Framework;
using TestClient.Core;
using TestClient.Model;
using TestClient.Networking;
using SharedWorld;

namespace TestClient.Scenes;

public sealed class OnlineCharacterSelectScene : SceneBase
{
    private const int PageSize = 3;
    private int _page;
    private int _selectedIndex = -1;
    private string _message = string.Empty;
    private CancellationTokenSource _cancellation;
    private Task _pending;

    public OnlineCharacterSelectScene(GameContext ctx) : base(ctx) { }

    public override void Enter()
    {
        Ctx.Online.State = OnlineConnectionState.CharacterSelection;
        _page = 0;
        _selectedIndex = Ctx.Online.Characters.Count > 0 ? 0 : -1;
    }

    public override void Leave()
    {
        _cancellation?.Cancel();
        _cancellation?.Dispose();
    }

    public override void Update(GameTime gameTime)
    {
        if (_pending is not null) return;
        for (var i = 0; i < PageSize; i++)
        {
            var index = _page * PageSize + i;
            if (index < Ctx.Online.Characters.Count && Ui.Clicked(Ctx, Card(i))) _selectedIndex = index;
        }
        if (Ui.Clicked(Ctx, PreviousButton, _page > 0)) { _page--; _selectedIndex = -1; }
        if (Ui.Clicked(Ctx, NextButton, (_page + 1) * PageSize < Ctx.Online.Characters.Count)) { _page++; _selectedIndex = -1; }
        if (Ui.Clicked(Ctx, CreateButton) && Ctx.Online.Characters.Count < PageSize)
            Ctx.Scenes.Change(new OnlineCharacterCreateScene(Ctx));
        else if (_selectedIndex >= 0 && Ui.Clicked(Ctx, DeleteButton)) StartDelete();
        else if (_selectedIndex >= 0 && Ui.Clicked(Ctx, EnterButton)) StartEntry();
        else if (Ui.Clicked(Ctx, BackButton)) { Ctx.Online.Reset(); Ctx.Gateway.Disconnect(); Ctx.Scenes.Change(new LoginScene(Ctx)); }
    }

    public override void Draw(GameTime gameTime)
    {
        Ui.Text(Ctx, $"온라인 캐릭터 선택 ({Ctx.Online.Characters.Count}/3)", new Vector2(50, 40), Color.White);
        for (var i = 0; i < PageSize; i++)
        {
            var index = _page * PageSize + i;
            var rect = Card(i);
            var selected = index == _selectedIndex;
            Ui.FillRect(Ctx, rect, selected ? new Color(60, 80, 70) : new Color(45, 45, 60));
            Ui.Border(Ctx, rect, 2, selected ? new Color(120, 220, 160) : new Color(90, 90, 110));
            if (index < Ctx.Online.Characters.Count)
            {
                var character = Ctx.Online.Characters[index];
                Ui.Text(Ctx, character.NickName, new Vector2(rect.X + 20, rect.Y + 16), Color.White);
                var visual = Character.FromOnline(character.NickName, character.BodyType, character.ClassCode);
                Ui.Text(Ctx, $"Lv.{character.Level}  {GameInfo.Name(visual.Gender)} {GameInfo.Name(visual.Class)}  ID {character.CharacterId}", new Vector2(rect.X + 20, rect.Y + 52), new Color(180, 180, 200));
            }
            else Ui.Text(Ctx, "비어 있음", new Vector2(rect.X + 20, rect.Y + 34), new Color(120, 120, 135));
        }
        Ui.DrawButton(Ctx, PreviousButton, "이전", _page > 0);
        Ui.DrawButton(Ctx, NextButton, "다음", (_page + 1) * PageSize < Ctx.Online.Characters.Count);
        Ui.DrawButton(Ctx, CreateButton, "생성", Ctx.Online.Characters.Count < PageSize);
        Ui.DrawButton(Ctx, DeleteButton, "삭제", _selectedIndex >= 0);
        Ui.DrawButton(Ctx, EnterButton, _pending is null ? "필드 입장" : "처리 중", _selectedIndex >= 0);
        Ui.DrawButton(Ctx, BackButton, "로그아웃");
        if (!string.IsNullOrEmpty(_message)) Ui.Text(Ctx, _message, new Vector2(50, 720), new Color(240, 150, 150));
    }

    private void StartDelete()
    {
        var character = Ctx.Online.Characters[_selectedIndex];
        Start(async token =>
        {
            var result = await Ctx.LoginApi.DeleteCharacterAsync(Ctx.Online.AccountId, Ctx.Online.AuthToken, Ctx.Online.SelectedWorldId!.Value, character.NickName, token);
            if (!result.IsSuccess) throw new InvalidOperationException(result.Message);
            await RefreshAsync(token); _selectedIndex = -1;
        });
    }

    private void StartEntry()
    {
        var selected = Ctx.Online.Characters[_selectedIndex];
        Start(async token =>
        {
            // 정원이 찼으면 줄을 선다(X05). 순번은 서버가 밀어 준다(P16) — 되묻지 않는다.
            // 서버가 시한을 넘겨 스트림을 닫으면 LoginQueued 로 돌아오므로 그때만 다시 연다.
            ApiCall<EnterFieldResponse> issued;
            while (true)
            {
                issued = await Ctx.LoginApi.WaitInEnterFieldQueueAsync(Ctx.Online.AccountId, Ctx.Online.AuthToken,
                    Ctx.Online.SelectedWorldId!.Value, Ctx.Online.SelectedChannelId, selected.NickName,
                    position => _message = $"접속 대기열 {position}번. 순서를 기다리는 중이다.", token);
                if (issued.ErrorCode != SharedProtocol.LoginApiErrorCode.LoginQueued) break;
            }
            if (!issued.IsSuccess || !int.TryParse(issued.Value.WorldAddressPort, out var port)) throw new InvalidOperationException(issued.IsSuccess ? "Gateway 주소가 올바르지 않습니다." : issued.Message);
            _message = string.Empty;
            await Ctx.Gateway.ConnectAsync(issued.Value.WorldAddressIp, port, token);
            // 끊겼을 때 같은 곳으로 다시 붙어야 하므로 주소를 남긴다(N05).
            Ctx.Online.GatewayHost = issued.Value.WorldAddressIp;
            Ctx.Online.GatewayPort = port;
            var login = await Ctx.Gateway.AuthenticateAsync(Ctx.Online.AccountId, issued.Value.EnterFieldToken, token);
            if (login.Result != 0) throw new InvalidOperationException($"Gateway 인증에 실패했습니다. ({login.Result})");
            var entry = await Ctx.Gateway.WaitForFieldEntryAsync(token);
            if (entry.Result != 0 || entry.CharacterId != selected.CharacterId || entry.WorldId != Ctx.Online.SelectedWorldId
                || !MapCatalog.TryGet(entry.MapId, out _) || !float.IsFinite(entry.SpawnX) || !float.IsFinite(entry.SpawnY)) throw new InvalidOperationException($"필드 입장에 실패했습니다. ({entry.Result})");
            Ctx.Online.FieldEntry = entry; Ctx.Online.SelectedCharacterId = selected.CharacterId; Ctx.Online.State = OnlineConnectionState.InField;
            Ctx.Scenes.Change(new FieldScene(Ctx, Character.FromOnline(selected.NickName, selected.BodyType, selected.ClassCode), entry));
        });
    }

    private async Task RefreshAsync(CancellationToken token)
    {
        var result = await Ctx.LoginApi.GetCharacterListAsync(Ctx.Online.AccountId, Ctx.Online.AuthToken, Ctx.Online.SelectedWorldId!.Value, token);
        if (!result.IsSuccess) throw new InvalidOperationException("목록을 다시 불러오지 못했습니다.");
        Ctx.Online.Characters = result.Value.CharacterInfoList;
    }

    private void Start(Func<CancellationToken, Task> operation)
    {
        _message = string.Empty; _cancellation = new CancellationTokenSource(); _pending = RunAsync(operation, _cancellation.Token);
    }
    private async Task RunAsync(Func<CancellationToken, Task> operation, CancellationToken token)
    {
        try { await operation(token); }
        catch (Exception exception) { _message = exception.Message; Ctx.Gateway.Disconnect(); Ctx.Online.State = OnlineConnectionState.CharacterSelection; }
        finally { _cancellation?.Dispose(); _cancellation = null; _pending = null; }
    }
    private static Rectangle Card(int index) => new(50, 130 + index * 110, 850, 95);
    private static Rectangle PreviousButton => new(50, 500, 150, 60);
    private static Rectangle NextButton => new(210, 500, 150, 60);
    private static Rectangle CreateButton => new(50, 800, 200, 65);
    private static Rectangle DeleteButton => new(275, 800, 200, 65);
    private static Rectangle EnterButton => new(1325, 800, 200, 65);
    private static Rectangle BackButton => new(1125, 800, 180, 65);
}
