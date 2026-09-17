using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
using System;
using System.Net.Http;
using System.IO;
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
    private readonly string _capturePath;
    private int _captureFrames;

    private const int ScreenWidth = 1600;
    private const int ScreenHeight = 900;

    public GameClient(string startScene = null, string capturePath = null)
    {
        _startScene = startScene;
        _capturePath = capturePath;

        _graphics = new GraphicsDeviceManager(this)
        {
            PreferredBackBufferWidth = ScreenWidth,
            PreferredBackBufferHeight = ScreenHeight,
        };
        Content.RootDirectory = "Content";
        IsMouseVisible = false;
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
            "field" => new FieldScene(_ctx, first ?? Character.Create("필드 테스트", Gender.Male, CharacterClass.Warrior)),
            "frost" => new FieldScene(_ctx, first ?? Character.Create("원정 검수", Gender.Male, CharacterClass.Warrior), 3),
            "cave" => new FieldScene(_ctx, first ?? Character.Create("동굴 검수", Gender.Male, CharacterClass.Warrior), 4),
            "dialogue" => new FieldScene(_ctx, first ?? Character.Create("대화 검수", Gender.Male, CharacterClass.Warrior), 1, 103),
            "assets" => new AssetPreviewScene(_ctx),
            "wardrobe" => new WardrobeScene(_ctx),
            "wardrobe-back" => new WardrobeScene(_ctx, TestClient.Rendering.Facing.Up),
            "wardrobe-side" => new WardrobeScene(_ctx, TestClient.Rendering.Facing.Right),
            "weapons" => new WardrobeScene(_ctx, showWeapons: true),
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
        _ctx.CursorKey = "cursor_default";
        _ctx.Scenes.Draw(gameTime);
        var mouse = _ctx.Input.MousePosition;
        if (IsActive && mouse.X >= 0 && mouse.Y >= 0 && mouse.X < ScreenWidth && mouse.Y < ScreenHeight)
            _ctx.Assets.Draw(_ctx.SpriteBatch, _ctx.CursorKey, new Rectangle(mouse.X, mouse.Y, 32, 32));
        _ctx.SpriteBatch.End();

        if (_capturePath is not null && ++_captureFrames == 30)
        {
            var pixels = new Color[pp.BackBufferWidth * pp.BackBufferHeight];
            GraphicsDevice.GetBackBufferData(pixels);
            using var texture = new Texture2D(GraphicsDevice, pp.BackBufferWidth, pp.BackBufferHeight);
            texture.SetData(pixels);
            string path = Path.GetFullPath(_capturePath);
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            using (var stream = File.Create(path)) texture.SaveAsPng(stream, texture.Width, texture.Height);
            Exit();
        }

        base.Draw(gameTime);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _ctx?.Gateway?.Dispose();
            _ctx?.Assets?.Dispose();
            _httpClient?.Dispose();
        }

        base.Dispose(disposing);
    }
}
