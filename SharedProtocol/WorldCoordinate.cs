using System;

namespace SharedProtocol;

/// <summary>
/// 대역폭을 줄이려고 좌표와 방향을 줄여 싣는 규칙이다.
///
/// 좌표는 float 4바이트 대신 ushort 2바이트로 보낸다. 가장 큰 맵이 6,400 × 4,096 픽셀이라
/// 1픽셀 눈금으로도 ushort(0~65,535) 안에 들어간다. 캐릭터가 초당 240픽셀로 움직이므로
/// 1픽셀의 오차는 4밀리초분의 이동이고, 클라이언트는 어차피 두 스냅샷 사이를 보간해 그린다.
///
/// 방향은 sbyte 두 개(8방향, 2바이트) 대신 1바이트 각도로 보낸다. 눈금이 256등분이라
/// 8방향보다 오히려 촘촘하면서 1바이트가 줄어든다.
///
/// 상용 서버라면 맵마다 원점과 눈금을 따로 두어 더 줄이겠지만, 여기서는 맵이 모두
/// ushort 범위 안이라 그 복잡도를 살 이유가 없다.
/// </summary>
public static class WorldCoordinate
{
    /// <summary>이 규칙이 담을 수 있는 최대 좌표(픽셀). 맵이 이보다 커지면 눈금을 다시 정해야 한다.</summary>
    public const float MaxPixel = ushort.MaxValue;

    public static ushort Encode(float value)
        => !float.IsFinite(value) ? (ushort)0 : (ushort)Math.Clamp(MathF.Round(value), 0f, MaxPixel);

    public static float Decode(ushort value) => value;

    /// <summary>이동 방향을 1바이트 각도로 만든다. 멈춰 있으면 직전 방향을 그대로 쓰라고 <paramref name="previous"/>를 돌려준다.</summary>
    public static byte EncodeFacing(float directionX, float directionY, byte previous)
    {
        if (directionX == 0f && directionY == 0f)
        {
            return previous;
        }

        var radians = MathF.Atan2(directionY, directionX);
        if (radians < 0f)
        {
            radians += MathF.Tau;
        }

        return (byte)((int)MathF.Round(radians / MathF.Tau * 256f) & 0xFF);
    }

    /// <summary>각도 1바이트를 라디안으로 되돌린다.</summary>
    public static float DecodeFacing(byte facing) => facing / 256f * MathF.Tau;
}
