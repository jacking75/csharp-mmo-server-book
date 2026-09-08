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

    /// <summary>사각형에 내접하는 타원을 가로 띠로 근사해 채운다(나뭇잎·바위·그림자 등).</summary>
    public static void FillEllipse(GameContext ctx, Rectangle bounds, Color color)
    {
        if (bounds.Width <= 0 || bounds.Height <= 0)
            return;

        int bands = Math.Clamp(bounds.Height / 5, 4, 14);
        float bandHeight = bounds.Height / (float)bands;
        float radiusX = bounds.Width / 2f;
        float radiusY = bounds.Height / 2f;
        float centerX = bounds.X + radiusX;
        float centerY = bounds.Y + radiusY;

        for (int i = 0; i < bands; i++)
        {
            float top = bounds.Y + i * bandHeight;
            float normalized = (top + bandHeight / 2f - centerY) / radiusY;
            float half = radiusX * MathF.Sqrt(MathF.Max(0f, 1f - normalized * normalized));
            FillRect(ctx, new Rectangle((int)(centerX - half), (int)top, (int)(half * 2f), (int)MathF.Ceiling(bandHeight)), color);
        }
    }

    /// <summary>사각형 안에 위쪽 꼭짓점을 향하는 삼각형을 가로 띠로 근사해 채운다(지붕·전나무).</summary>
    public static void FillTriangleUp(GameContext ctx, Rectangle bounds, Color color)
    {
        if (bounds.Width <= 0 || bounds.Height <= 0)
            return;

        int bands = Math.Clamp(bounds.Height / 4, 4, 16);
        float bandHeight = bounds.Height / (float)bands;
        float centerX = bounds.X + bounds.Width / 2f;

        for (int i = 0; i < bands; i++)
        {
            float half = bounds.Width / 2f * ((i + 1) / (float)bands);
            FillRect(ctx, new Rectangle((int)(centerX - half), (int)(bounds.Y + i * bandHeight), (int)(half * 2f), (int)MathF.Ceiling(bandHeight)), color);
        }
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

    /// <summary>
    /// 텍스트 입력 필드를 그린다. focused면 테두리를 강조하고, 텍스트 끝에서 커서를 깜빡인다.
    /// mask가 true면 글자를 '*'로 가려 비밀번호처럼 보이게 한다.
    /// </summary>
    public static void DrawTextField(GameContext ctx, Rectangle box, string text, bool focused, GameTime time, bool mask = false)
    {
        FillRect(ctx, box, new Color(35, 35, 45));
        Border(ctx, box, 2, focused ? new Color(120, 220, 160) : new Color(90, 90, 110));

        string shown = mask ? new string('*', text.Length) : text;
        float glyphH = ctx.Font.MeasureString("A").Y;
        var pos = new Vector2(box.X + 15, box.Y + (box.Height - glyphH) / 2f);
        Text(ctx, shown, pos, Color.White);

        // 0.5초 주기로 깜빡이는 커서(폰트에 '|'가 없어도 되도록 막대로 그린다).
        if (focused && (int)(time.TotalGameTime.TotalSeconds * 2) % 2 == 0)
        {
            float w = ctx.Font.MeasureString(shown).X;
            FillRect(ctx, new Rectangle((int)(pos.X + w) + 2, (int)pos.Y + 2, 3, (int)(glyphH - 4)), Color.White);
        }
    }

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
