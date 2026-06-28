using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;
using TestClient.Core;
using TestClient.Model;
using TestClient.Rendering;

namespace TestClient.Scenes;

/// <summary>2.5D 쿼터뷰 필드. 8방향 이동 + 본 기반 걷기 애니메이션으로 표현한다.</summary>
public sealed class FieldScene : SceneBase
{
    private readonly Character _character;

    private float _wx;      // 좌우 위치 [-1, 1]
    private float _depth;   // 깊이 [0, 1] (1=먼쪽)
    private float _phase;   // 걷기 사이클 위상(라디안)
    private Facing _facing = Facing.Down; // 마지막으로 향한 방향

    private const float WxSpeed = 0.6f;     // 초당 가로 이동
    private const float DepthSpeed = 0.4f;  // 초당 깊이 이동
    private const float WalkSpeed = 9f;     // 걷기 위상 속도(rad/s)
    private const float BaseScale = 0.95f;
    private const float FootCanvasY = 308f; // 캔버스에서 발이 닿는 y

    public FieldScene(GameContext ctx, Character character) : base(ctx)
    {
        _character = character;
    }

    public override void Enter()
    {
        _wx = 0f;
        _depth = 0.35f;
        _phase = 0f;
    }

    public override void Update(GameTime gameTime)
    {
        float dt = (float)gameTime.ElapsedGameTime.TotalSeconds;
        var kb = Keyboard.GetState();

        float dx = 0f, dz = 0f;
        if (kb.IsKeyDown(Keys.Left) || kb.IsKeyDown(Keys.A)) dx -= 1f;
        if (kb.IsKeyDown(Keys.Right) || kb.IsKeyDown(Keys.D)) dx += 1f;
        if (kb.IsKeyDown(Keys.Up) || kb.IsKeyDown(Keys.W)) dz += 1f;   // 위 = 먼쪽
        if (kb.IsKeyDown(Keys.Down) || kb.IsKeyDown(Keys.S)) dz -= 1f;

        bool moving = dx != 0f || dz != 0f;

        _wx = MathHelper.Clamp(_wx + dx * WxSpeed * dt, -1f, 1f);
        _depth = MathHelper.Clamp(_depth + dz * DepthSpeed * dt, 0f, 1f);

        // 우세한 축으로 바라보는 방향 결정(좌우가 상하보다 우선).
        if (dx != 0f)
            _facing = dx < 0f ? Facing.Left : Facing.Right;
        else if (dz > 0f)
            _facing = Facing.Up;
        else if (dz < 0f)
            _facing = Facing.Down;

        if (moving)
            _phase += WalkSpeed * dt;
        else
            _phase = 0f; // 정지하면 정지 포즈로

        if (Ctx.Input.LeftClicked)
        {
            if (EquipBtn.Contains(Ctx.Input.MousePosition))
                Ctx.Scenes.Change(new EquipmentScene(Ctx, _character));
            else if (BackBtn.Contains(Ctx.Input.MousePosition))
                Ctx.Scenes.Change(new CharacterSelectScene(Ctx));
        }
    }

    public override void Draw(GameTime gameTime)
    {
        IsoFloor.DrawFloor(Ctx);

        float scale = BaseScale * IsoFloor.ScaleAt(_depth);
        Vector2 feet = IsoFloor.Project(Ctx, _wx, _depth);
        var topLeft = new Vector2(
            feet.X - CharacterRenderer.CanvasWidth / 2f * scale,
            feet.Y - FootCanvasY * scale);

        bool walking = _phase != 0f;
        Pose pose = walking ? Pose.Walk(_phase) : Pose.Idle;
        CharacterRenderer.Draw(Ctx, _character, topLeft, scale, pose, _facing);

        Ui.Text(Ctx, $"필드 - {_character.Name} ({GameInfo.Name(_character.Gender)} {GameInfo.Name(_character.Class)})",
            new Vector2(20, 16), Color.White);
        Ui.Text(Ctx, "방향키 또는 WASD로 8방향 이동", new Vector2(20, 46), new Color(20, 30, 50));

        Ui.DrawButton(Ctx, EquipBtn, "장비");
        Ui.DrawButton(Ctx, BackBtn, "캐릭터 선택");
    }

    private static Rectangle EquipBtn => new(1360, 16, 100, 48);
    private static Rectangle BackBtn => new(1468, 16, 120, 48);
}
