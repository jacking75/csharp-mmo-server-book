using FieldServer.World;
using SharedProtocol;

namespace UnitTests;

/// <summary>Field 테스트가 쓰는 최소 입장 정보와 캐릭터를 만든다. Map 1 Spawn(1312, 896)이 기본 위치다.</summary>
internal static class FieldFixtures
{
    public const string AdmissionId = "admission";

    public static FieldJoinRequest Admission() => new()
    {
        GatewayInstanceId = "gateway",
        AdmissionId = AdmissionId,
        SessionId = "session",
        AccountId = 1,
        CharacterId = 1,
        NickName = "Tester",
        WorldId = 1,
        ChannelId = 1,
        MapId = 1,
    };

    public static RuntimeData Runtime(float x = 1312f, float y = 896f, int level = 3)
        => new() { MapId = 1, PositionX = x, PositionY = y, Level = level };

    public static PlayerState Player(TimeProvider time, float x = 1312f, float y = 896f, int level = 3)
        => new(Admission(), Runtime(x, y, level), time);

    /// <summary>지속 시간과 증가량만 다른 자기 버프 스킬을 만든다.</summary>
    public static SkillData Buff(int skillId, SkillBuffKind kind, int value, int durationMs) => new()
    {
        SkillId = skillId,
        Name = $"버프{skillId}",
        Kind = (byte)SkillKind.Buff,
        Target = (byte)SkillTarget.Self,
        BuffKind = (byte)kind,
        BuffValue = value,
        DurationMs = durationMs,
        RequiredLevel = 1,
    };
}
