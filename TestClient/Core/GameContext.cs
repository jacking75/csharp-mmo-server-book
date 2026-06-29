using System;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using TestClient.Model;

namespace TestClient.Core;

/// <summary>씬들이 공유하는 서비스 묶음.</summary>
public sealed class GameContext
{
    public SpriteBatch SpriteBatch;
    public SpriteFont Font;
    public AssetLibrary Assets;
    public InputState Input;
    public SceneManager Scenes;
    public CharacterStore Store;
    public GameWindow Window;
    public ImeHandler Ime;
    public Action ExitGame;

    public int ScreenWidth;
    public int ScreenHeight;
}
