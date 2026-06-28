using Microsoft.Xna.Framework;
using TestClient.Core;

namespace TestClient.Rendering;

/// <summary>
/// 가짜 원근 바닥으로 2.5D 쿼터뷰를 표현한다.
/// 깊이 t∈[0,1] : 0=근(화면 아래, 크게), 1=원(화면 위, 작게).
/// 좌우 wx∈[-1,1] : 화면 가로 위치(깊이에 따라 폭이 좁아짐).
/// </summary>
public static class IsoFloor
{
    private const float FarY = 300f;   // 먼쪽(위) 발 라인
    private const float NearY = 820f;  // 가까운쪽(아래) 발 라인
    private const float FarHalf = 260f;  // 먼쪽 바닥 반폭
    private const float NearHalf = 760f; // 가까운쪽 바닥 반폭
    private const float FarScale = 0.5f;
    private const float NearScale = 1.0f;

    public static float ScaleAt(float t) => MathHelper.Lerp(NearScale, FarScale, t);

    private static float ScreenY(float t) => MathHelper.Lerp(NearY, FarY, t);
    private static float HalfWidth(float t) => MathHelper.Lerp(NearHalf, FarHalf, t);

    /// <summary>(wx, t)에 선 캐릭터의 발 위치(화면 좌표).</summary>
    public static Vector2 Project(GameContext ctx, float wx, float t)
    {
        float cx = ctx.ScreenWidth / 2f;
        return new Vector2(cx + wx * HalfWidth(t), ScreenY(t));
    }

    /// <summary>바닥 트라페조이드 + 쿼터뷰 격자선을 그린다.</summary>
    public static void DrawFloor(GameContext ctx)
    {
        // 하늘(먼쪽 위 배경)
        Ui.FillRect(ctx, new Rectangle(0, 0, ctx.ScreenWidth, (int)FarY), new Color(120, 170, 210));

        float cx = ctx.ScreenWidth / 2f;
        var nearColor = new Color(96, 150, 78);
        var farColor = new Color(60, 104, 58);

        // 바닥: 먼쪽(좁음)→가까운쪽(넓음) 가로 띠를 쌓아 원근 트라페조이드를 만든다.
        int top = (int)FarY;
        int bottom = (int)NearY;
        for (int y = top; y < bottom; y++)
        {
            float t = (NearY - y) / (NearY - FarY); // y=NearY→0, y=FarY→1
            float half = HalfWidth(t);
            Color c = Color.Lerp(nearColor, farColor, t);
            Ui.FillRect(ctx, new Rectangle((int)(cx - half), y, (int)(half * 2f), 1), c);
        }

        var grid = new Color(255, 255, 255, 40);

        // 등깊이 가로 격자선
        for (int i = 0; i <= 8; i++)
        {
            float t = i / 8f;
            Ui.DrawLine(ctx, Project(ctx, -1f, t), Project(ctx, 1f, t), 1.5f, grid);
        }

        // 깊이로 수렴하는 세로 격자선
        for (int i = 0; i <= 8; i++)
        {
            float wx = -1f + i / 4f;
            Ui.DrawLine(ctx, Project(ctx, wx, 0f), Project(ctx, wx, 1f), 1.5f, grid);
        }
    }
}
