using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
using System;
using System.Net.Http;
using SharedProtocol;
using TestClient.Core;
using TestClient.Model;
using TestClient.Networking;
using TestClient.Scenes;

namespace TestClient;

public class GameClient : Game
{
    private readonly GraphicsDeviceManager _graphics;
    private GameContext _ctx;
    private readonly string _startScene;
    private HttpClient _httpClient;

    private const int ScreenWidth = 1600;
    private const int ScreenHeight = 900;

    public GameClient(string startScene = null)
    {
        _startScene = startScene;

        _graphics = new GraphicsDeviceManager(this)
        {
            PreferredBackBufferWidth = ScreenWidth,
            PreferredBackBufferHeight = ScreenHeight,
        };
        Content.RootDirectory = "Content";
        IsMouseVisible = true;
    }

    protected override void LoadContent()
    {
        var networkOptions = ClientNetworkOptions.Load();
        _httpClient = PinnedHttpClient.Create(new Uri(networkOptions.LoginServerBaseUrl),
            networkOptions.LoginCertificateThumbprint, TimeSpan.FromSeconds(networkOptions.HttpTimeoutSeconds));
        _ctx = new GameContext
        {
            SpriteBatch = new SpriteBatch(GraphicsDevice),
            Font = Content.Load<SpriteFont>("GameFont"),
            Assets = new AssetLibrary(GraphicsDevice),
            Input = new InputState(Window, ScreenWidth, ScreenHeight),
            Scenes = new SceneManager(),
            Store = new CharacterStore(),
            Window = Window,
            Ime = new ImeHandler(Window.Handle),
            ExitGame = Exit,
            NetworkOptions = networkOptions,
            LoginApi = new LoginApiClient(_httpClient, networkOptions),
            Gateway = new GatewayClient(networkOptions),
            Online = new OnlineSession(),
            ScreenWidth = ScreenWidth,
            ScreenHeight = ScreenHeight,
        };

        _ctx.Scenes.Change(CreateStartScene());
    }

    private IScene CreateStartScene()
    {
        var first = _ctx.Store.Characters.Count > 0 ? _ctx.Store.Characters[0] : null;
        return _startScene switch
        {
            "select" => new CharacterSelectScene(_ctx),
            "create" => new CharacterCreateScene(_ctx),
            "field" when first != null => new FieldScene(_ctx, first),
            "equip" => new EquipmentScene(_ctx,
                first ?? Character.Create("장비 테스트", Gender.Male, CharacterClass.Warrior)),
            _ => new LoginScene(_ctx),
        };
    }

    protected override void Update(GameTime gameTime)
    {
        if (Keyboard.GetState().IsKeyDown(Keys.Escape))
            Exit();

        _ctx.Input.Update();
        _ctx.Scenes.Update(gameTime);

        base.Update(gameTime);
    }

    protected override void Draw(GameTime gameTime)
    {
        GraphicsDevice.Clear(new Color(24, 24, 32));

        // UI는 1280x720 디자인 공간에 그리고, 실제 백버퍼 크기에 맞춰 스케일한다.
        // (창을 키워도 UI가 꽉 차고, 마우스 좌표 역변환과 짝을 이뤄 클릭이 정확히 맞는다.)
        var pp = GraphicsDevice.PresentationParameters;
        var scale = Matrix.CreateScale(
            pp.BackBufferWidth / (float)ScreenWidth,
            pp.BackBufferHeight / (float)ScreenHeight,
            1f);

        _ctx.SpriteBatch.Begin(samplerState: SamplerState.LinearClamp, transformMatrix: scale);
        _ctx.Scenes.Draw(gameTime);
        _ctx.SpriteBatch.End();

        base.Draw(gameTime);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _ctx?.Gateway?.Dispose();
            _httpClient?.Dispose();
        }

        base.Dispose(disposing);
    }
}
