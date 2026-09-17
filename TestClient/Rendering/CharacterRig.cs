using System;
using Microsoft.Xna.Framework;

namespace TestClient.Rendering;

/// <summary>캐릭터가 바라보는 방향. 이동 방향에서 결정된다.</summary>
public enum Facing
{
    Down,  // 정면(화면 아래로 이동)
    Up,    // 뒷모습(위로 이동)
    Left,  // 측면(왼쪽으로 이동)
    Right, // 측면(오른쪽으로 이동)
}

/// <summary>그리는 순서(뒤→앞)와 일치하도록 나열한 본 목록.</summary>
public enum Bone
{
    LegR,  // 화면 왼다리(캐릭터 오른다리)
    LegL,  // 화면 오른다리(캐릭터 왼다리)
    Torso, // 몸통
    ArmL,  // 화면 오른팔(캐릭터 왼팔) - 방패
    Head,  // 머리 - 모자
    ArmR,  // 화면 왼팔(캐릭터 오른팔) - 무기
}

/// <summary>
/// 200x320 정면 캔버스를 본 단위로 잘라(slice) 변형하기 위한 스켈레톤 정의.
/// 팔 컬럼(x&lt;66, x&gt;134)에는 다리가 없으므로 전체 높이를 차지하고,
/// 가운데 컬럼만 몸통(위)/다리(아래)로 나눠 손이 다리 본에 잘리지 않게 한다.
/// 영역들은 캔버스를 빈틈/중첩 없이 타일링하므로 정지 포즈는 통짜 그림과 동일하다.
/// </summary>
public static class CharacterRig
{
    public const int CanvasW = 200;
    public const int CanvasH = 320;

    /// <summary>뒤에서 앞 순서. 이 순서대로 겹쳐 그린다.</summary>
    public static readonly Bone[] DrawOrder =
        { Bone.LegR, Bone.LegL, Bone.Torso, Bone.ArmL, Bone.Head, Bone.ArmR };

    /// <summary>본이 담당하는 원본 캔버스 영역.</summary>
    public static Rectangle Slice(Bone b) => b switch
    {
        Bone.Head => new Rectangle(0, 0, 200, 86),
        Bone.ArmR => new Rectangle(0, 86, 66, 234),
        Bone.ArmL => new Rectangle(134, 86, 66, 234),
        Bone.Torso => new Rectangle(66, 86, 68, 110),
        Bone.LegR => new Rectangle(66, 196, 34, 124),
        Bone.LegL => new Rectangle(100, 196, 34, 124),
        _ => new Rectangle(0, 0, CanvasW, CanvasH),
    };

    /// <summary>회전 피벗(캔버스 좌표). 관절 위치.</summary>
    public static Vector2 Pivot(Bone b) => b switch
    {
        Bone.Head => new Vector2(100, 86),   // 목
        Bone.ArmR => new Vector2(51, 100),   // 오른 어깨
        Bone.ArmL => new Vector2(149, 100),  // 왼 어깨
        Bone.Torso => new Vector2(100, 196), // 골반
        Bone.LegR => new Vector2(85, 198),   // 오른 고관절
        Bone.LegL => new Vector2(115, 198),  // 왼 고관절
        _ => new Vector2(100, 160),
    };
}

/// <summary>본별 회전각(라디안)과 전체 수직 보정으로 한 프레임의 자세를 표현한다.</summary>
public struct Pose
{
    public float LegR, LegL, Torso, ArmL, Head, ArmR;
    public bool AttackWeapon;
    public Vector2 Root; // 캔버스 단위 전체 이동(상하 bob 등)

    public readonly float Rotation(Bone b) => b switch
    {
        Bone.LegR => LegR,
        Bone.LegL => LegL,
        Bone.Torso => Torso,
        Bone.ArmL => ArmL,
        Bone.Head => Head,
        Bone.ArmR => ArmR,
        _ => 0f,
    };

    /// <summary>모든 관절이 0인 정지 자세(통짜 그림과 동일).</summary>
    public static Pose Idle => default;

    public static Pose Attack(float progress)
    {
        float swing = MathF.Sin(Math.Clamp(progress, 0, 1) * MathF.PI);
        return new() { ArmR = -1.1f * swing, ArmL = -.65f * swing, Torso = .08f * swing, Root = new(0, -4 * swing), AttackWeapon = true };
    }

    public static Pose Cast(float progress)
    {
        float lift = MathF.Sin(Math.Clamp(progress, 0, 1) * MathF.PI);
        return new() { ArmR = .65f * lift, ArmL = -.65f * lift, Head = -.07f * lift };
    }

    public static Pose Hit(float progress)
    {
        float recoil = MathF.Sin(Math.Clamp(progress, 0, 1) * MathF.PI);
        return new() { Torso = -.16f * recoil, Head = -.1f * recoil, Root = new(-5 * recoil, 2 * recoil) };
    }

    public static Facing Direction(byte angle) => angle < 32 || angle >= 224 ? Facing.Right
        : angle < 96 ? Facing.Down : angle < 160 ? Facing.Left : Facing.Up;

    /// <summary>
    /// 정면/뒷모습 전용 걷기. 좌우 회전 없이 상하 bob만 준다.
    /// (정면에서 팔다리 본을 회전하면 손발이 좌우로 벌어져 이상해 보이므로.)
    /// </summary>
    public static Pose WalkFront(float phase)
        => new() { Root = new Vector2(0, -3f * MathF.Abs(MathF.Sin(phase))) };

    /// <summary>phase(라디안)로 구동되는 걷기 사이클. 팔다리 역위상 + 상하 bob.</summary>
    public static Pose Walk(float phase)
    {
        float s = MathF.Sin(phase);
        const float legSwing = 0.45f;
        const float armSwing = 0.32f;
        const float bob = 3f;

        return new Pose
        {
            LegR = legSwing * s,
            LegL = -legSwing * s,
            ArmR = -armSwing * s, // 같은 쪽 다리와 반대로
            ArmL = armSwing * s,
            Torso = 0.04f * s,
            Head = 0f,
            Root = new Vector2(0, -bob * MathF.Abs(s)),
        };
    }
}
