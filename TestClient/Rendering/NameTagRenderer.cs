using System;
using Microsoft.Xna.Framework;
using TestClient.Core;

namespace TestClient.Rendering;

/// <summary>엔티티 머리 위의 이름표와 HP 막대를 그린다.</summary>
public static class NameTagRenderer
{
    private const int BarWidth = 64;
    private const int BarHeight = 7;

    /// <param name="anchor">이름표 아래쪽 가운데(화면 좌표).</param>
    public static void Draw(GameContext ctx, string name, Vector2 anchor, int hp, int maxHp, Color nameColor)
    {
        Vector2 size = ctx.Font.MeasureString(name);
        var bar = new Rectangle((int)(anchor.X - BarWidth / 2f), (int)anchor.Y - BarHeight, BarWidth, BarHeight);
        var plate = new Rectangle((int)(anchor.X - size.X / 2f) - 6, (int)(bar.Y - size.Y) - 6, (int)size.X + 12, (int)size.Y + 4);

        Ui.FillRect(ctx, plate, Color.Black * 0.45f);
        Ui.Text(ctx, name, new Vector2(plate.X + 6, plate.Y + 2), nameColor);

        if (maxHp <= 0)
            return;

        Ui.FillRect(ctx, bar, Color.Black * 0.55f);
        int filled = (int)((bar.Width - 2) * Math.Clamp(hp / (float)maxHp, 0f, 1f));
        Ui.FillRect(ctx, new Rectangle(bar.X + 1, bar.Y + 1, filled, bar.Height - 2),
            hp * 2 <= maxHp ? new Color(228, 92, 72) : new Color(108, 208, 118));
    }
}
