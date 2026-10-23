namespace SharedWorld;

/// <summary>
/// 이동 속도(픽셀/초)의 상한. 표 검증과 Field·NPC가 같은 값을 쓴다.
/// 도착점만 검사하는 충돌은 한 틱(50ms) 걸음이 칸 한 개(64px)를 넘으면 벽을 건너뛴다(터널링).
/// 이동 속도 버프가 최대(+100%, <see cref="SkillBuffLimits.MoveSpeedPercent"/>)여도 64px 이하가 되도록
/// 기본 속도를 640px/s(버프 없이 32px, 버프 최대 64px)로 묶는다. 현재 자료의 가장 빠른 값은 260이다.
/// </summary>
public static class MovementLimits
{
    public const float MaxSpeedPerSecond = 640f;
}
