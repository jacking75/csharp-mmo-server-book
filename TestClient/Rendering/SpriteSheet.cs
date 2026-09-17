using System;
using Microsoft.Xna.Framework;

namespace TestClient.Rendering;

/// <summary>가로 한 줄 시트. 일회성 연출은 마지막 프레임에서 멈춘다.</summary>
public sealed record SpriteSheet(int FrameWidth, int FrameHeight, int FrameCount, int Fps)
{
    public float Duration => FrameCount / (float)Fps;

    public Rectangle Frame(float seconds, bool loop = true)
    {
        int frame = (int)(Math.Max(0, seconds) * Fps);
        frame = loop ? frame % FrameCount : Math.Min(frame, FrameCount - 1);
        return new Rectangle(frame * FrameWidth, 0, FrameWidth, FrameHeight);
    }
}
