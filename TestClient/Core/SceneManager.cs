using Microsoft.Xna.Framework;

namespace TestClient.Core;

/// <summary>현재 씬을 보관하고 전환한다. 전환은 다음 Update 시작 시점에 적용된다.</summary>
public sealed class SceneManager
{
    private IScene _current;
    private IScene _pending;

    public IScene Current => _current;

    public void Change(IScene next) => _pending = next;

    public void Update(GameTime gameTime)
    {
        if (_pending != null)
        {
            _current?.Leave();
            _current = _pending;
            _pending = null;
            _current.Enter();
        }

        _current?.Update(gameTime);
    }

    public void Draw(GameTime gameTime) => _current?.Draw(gameTime);
}
