namespace SharedWorld;

/// <summary>
/// 버프 값의 상한(%). 표 검증과 Field가 같은 값을 쓴다.
/// 이동 속도는 한 틱 걸음이 벽 두께(64px)를 넘으면 벽을 건너뛰므로 그보다 한참 아래로 묶는다 —
/// 기본 속도 240px/s에서 한 틱은 12px이고, 100%여도 24px이다.
/// </summary>
public static class SkillBuffLimits
{
    public const int MoveSpeedPercent = 100;
    public const int DefensePercent = 100; // 100%여도 CombatFormula.Reduce 가 최소 1은 남긴다
    public const int AttackPowerPercent = 300;

    /// <summary>buffKind 는 SkillBuffKind 의 숫자 값이다(1 공격력, 2 이동 속도, 3 방어).</summary>
    public static int MaxPercent(int buffKind) => buffKind switch
    {
        2 => MoveSpeedPercent,
        3 => DefensePercent,
        1 => AttackPowerPercent,
        _ => 0,
    };
}
