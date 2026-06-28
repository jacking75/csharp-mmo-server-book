using System;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace TestClient.Core;

/// <summary>즉시 모드(immediate-mode) 스타일의 간단한 UI 헬퍼.</summary>
public static class Ui
{
    public static void FillRect(GameContext ctx, Rectangle rect, Color color)
        => ctx.SpriteBatch.Draw(ctx.Assets.Pixel, rect, color);

    /// <summary>1x1 픽셀을 회전·스케일해 임의 각도의 선분을 그린다(격자선 등).</summary>
    public static void DrawLine(GameContext ctx, Vector2 a, Vector2 b, float thickness, Color color)
    {
        Vector2 d = b - a;
        float len = d.Length();
        if (len < 0.001f)
            return;

        float angle = MathF.Atan2(d.Y, d.X);
        ctx.SpriteBatch.Draw(ctx.Assets.Pixel, a, null, color, angle,
            new Vector2(0f, 0.5f), new Vector2(len, thickness), SpriteEffects.None, 0f);
    }

    public static void Border(GameContext ctx, Rectangle rect, int thickness, Color color)
    {
        FillRect(ctx, new Rectangle(rect.X, rect.Y, rect.Width, thickness), color);
        FillRect(ctx, new Rectangle(rect.X, rect.Bottom - thickness, rect.Width, thickness), color);
        FillRect(ctx, new Rectangle(rect.X, rect.Y, thickness, rect.Height), color);
        FillRect(ctx, new Rectangle(rect.Right - thickness, rect.Y, thickness, rect.Height), color);
    }

    public static void Text(GameContext ctx, string text, Vector2 pos, Color color)
        => ctx.SpriteBatch.DrawString(ctx.Font, text, pos, color);

    public static void TextCentered(GameContext ctx, string text, Rectangle area, Color color)
    {
        Vector2 size = ctx.Font.MeasureString(text);
        var pos = new Vector2(
            area.X + (area.Width - size.X) / 2f,
            area.Y + (area.Height - size.Y) / 2f);
        ctx.SpriteBatch.DrawString(ctx.Font, text, pos, color);
    }

    /// <summary>
    /// 버튼이 이번 프레임에 클릭됐는지 검사한다. 입력 처리는 반드시 Update()에서 호출해야
    /// 클릭 엣지가 누락되지 않는다. (그리기는 DrawButton 사용)
    /// </summary>
    public static bool Clicked(GameContext ctx, Rectangle rect, bool enabled = true)
        => enabled && rect.Contains(ctx.Input.MousePosition) && ctx.Input.LeftClicked;

    /// <summary>버튼을 그린다. Draw()에서만 호출. 클릭 판정은 Clicked 로 따로 한다.</summary>
    public static void DrawButton(GameContext ctx, Rectangle rect, string label, bool enabled = true, bool selected = false)
    {
        bool hover = enabled && rect.Contains(ctx.Input.MousePosition);

        Color fill;
        if (!enabled) fill = new Color(45, 45, 55);
        else if (selected) fill = new Color(70, 110, 90);
        else if (hover) fill = new Color(85, 85, 120);
        else fill = new Color(55, 55, 80);

        FillRect(ctx, rect, fill);
        Border(ctx, rect, 2, selected ? new Color(120, 220, 160) : new Color(120, 120, 160));
        TextCentered(ctx, label, rect, enabled ? Color.White : new Color(120, 120, 130));
    }
}
