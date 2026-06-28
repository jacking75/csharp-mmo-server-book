using Microsoft.Xna.Framework;

namespace TestClient.Core;

public interface IScene
{
    void Enter();
    void Update(GameTime gameTime);
    void Draw(GameTime gameTime);
    void Leave();
}

/// <summary>씬 공통 기반. Enter/Leave 는 필요할 때만 재정의한다.</summary>
public abstract class SceneBase : IScene
{
    protected readonly GameContext Ctx;

    protected SceneBase(GameContext ctx) => Ctx = ctx;

    public virtual void Enter() { }
    public abstract void Update(GameTime gameTime);
    public abstract void Draw(GameTime gameTime);
    public virtual void Leave() { }
}
