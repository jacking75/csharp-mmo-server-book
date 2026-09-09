using System;
using Microsoft.Xna.Framework;
using SharedProtocol;
using TestClient.Core;
using TestClient.Networking;

namespace TestClient.Rendering;

/// <summary>필드 NPC를 발 위치 기준으로 그린다. 몸통 위에 이름과 HP 막대를 붙인다.</summary>
public static class NpcRenderer
{
    private const int BodyWidth = 48;
    private const int BodyHeight = 40;

    private static readonly Color Body = new(214, 118, 62);
    private static readonly Color BodyDark = new(160, 76, 40);
    private static readonly Color BodyLight = new(244, 176, 108);

    /// <param name="feet">NPC 발 위치(화면 좌표).</param>
    public static void Draw(GameContext ctx, OnlineNpcView npc, Vector2 feet, float time)
    {
        // 제자리에서 살짝 위아래로 흔들려 살아 있는 것처럼 보이게 한다.
        float bob = MathF.Sin(time * 3f + npc.NpcId) * 3f;
        var body = new Rectangle((int)feet.X - BodyWidth / 2, (int)(feet.Y - BodyHeight + bob), BodyWidth, BodyHeight);

        Ui.FillEllipse(ctx, new Rectangle(body.X + 4, (int)feet.Y - 7, BodyWidth - 8, 12), Color.Black * 0.25f);
        Ui.FillEllipse(ctx, body, BodyDark);
        Ui.FillEllipse(ctx, new Rectangle(body.X + 3, body.Y + 3, body.Width - 6, body.Height - 9), Body);
        Ui.FillEllipse(ctx, new Rectangle(body.X + 8, body.Y + 6, body.Width / 3, body.Height / 4), BodyLight);

        DrawEye(ctx, body.X + body.Width / 3 - 5, body.Y + body.Height / 2 - 4);
        DrawEye(ctx, body.X + body.Width * 2 / 3 - 5, body.Y + body.Height / 2 - 4);

        NameTagRenderer.Draw(ctx, $"NPC {npc.NpcId}", new Vector2(feet.X, body.Y - 8), npc.Hp, npc.MaxHp, new Color(255, 214, 120));
    }

    private static void DrawEye(GameContext ctx, int x, int y)
    {
        Ui.FillEllipse(ctx, new Rectangle(x, y, 10, 11), Color.White);
        Ui.FillEllipse(ctx, new Rectangle(x + 3, y + 3, 5, 6), new Color(32, 26, 30));
    }
}
