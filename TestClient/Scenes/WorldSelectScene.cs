using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Xna.Framework;
using TestClient.Core;
using TestClient.Networking;

namespace TestClient.Scenes;

public sealed class WorldSelectScene : SceneBase
{
    private int _selectedIndex;
    private string _error = string.Empty;
    private CancellationTokenSource _cancellation;
    private Task<ApiCall<CharacterListResponse>> _pending;
    private long _generation;

    public WorldSelectScene(GameContext ctx) : base(ctx) { }

    public override void Enter()
    {
        Ctx.Online.Worlds = Ctx.Online.Worlds.OrderBy(world => world.Id).ToList();
        _selectedIndex = 0;
    }

    public override void Leave()
    {
        _cancellation?.Cancel();
        _cancellation?.Dispose();
    }

    public override void Update(GameTime gameTime)
    {
        CompleteRequest();
        if (_pending is not null) return;
        for (var i = 0; i < Ctx.Online.Worlds.Count; i++)
        {
            if (Ui.Clicked(Ctx, WorldButton(i))) _selectedIndex = i;
        }

        if (Ui.Clicked(Ctx, SelectButton) && Ctx.Online.Worlds.Count > 0)
        {
            var world = Ctx.Online.Worlds[_selectedIndex];
            Ctx.Online.SelectedWorldId = world.Id;
            _generation = Ctx.Online.Generation;
            _error = string.Empty;
            _cancellation = new CancellationTokenSource();
            _pending = Ctx.LoginApi.GetCharacterListAsync(Ctx.Online.AccountId, Ctx.Online.AuthToken, world.Id,
                _cancellation.Token);
        }
    }

    public override void Draw(GameTime gameTime)
    {
        Ui.Text(Ctx, "월드 선택", new Vector2(50, 40), Color.White);
        if (Ctx.Online.Worlds.Count == 0)
        {
            Ui.Text(Ctx, "이용 가능한 월드가 없다.", new Vector2(50, 120), new Color(240, 130, 130));
        }

        for (var i = 0; i < Ctx.Online.Worlds.Count; i++)
        {
            var world = Ctx.Online.Worlds[i];
            Ui.DrawButton(Ctx, WorldButton(i), $"{world.Id}. {world.Name}", _pending is null, i == _selectedIndex);
        }

        Ui.DrawButton(Ctx, SelectButton, _pending is null ? "선택" : "캐릭터 조회 중",
            _pending is null && Ctx.Online.Worlds.Count > 0);
        if (!string.IsNullOrEmpty(_error)) Ui.Text(Ctx, _error, new Vector2(50, 760), new Color(240, 130, 130));
    }

    private void CompleteRequest()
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
            Ctx.Online.Characters = result.Value.CharacterInfoList;
            Ctx.Scenes.Change(new OnlineCharacterSelectScene(Ctx));
        }
        catch { _error = "캐릭터 조회 중 오류가 발생했다."; }
    }

    private static Rectangle WorldButton(int index) => new(50, 120 + index * 75, 600, 60);
    private static Rectangle SelectButton => new(50, 680, 220, 60);
}
