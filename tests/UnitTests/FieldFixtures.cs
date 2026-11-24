using FieldServer.World;
using SharedProtocol;

namespace UnitTests;

/// <summary>Field 테스트가 쓰는 최소 입장 정보와 캐릭터를 만든다. Map 1 Spawn(1312, 896)이 기본 위치다.</summary>
internal static class FieldFixtures
{
    public const string AdmissionId = "admission";

    /// <summary>전사 1~3레벨만 담은 최소 능력치 표. 값은 database/fixtures/combat.json과 같은 규칙을 따른다.</summary>
    public static StatCatalog Stats()
    {
        var catalog = new StatCatalog();
        catalog.Load(
            [
                Stat(level: 1, maxHp: 100, attack: 10, defence: 5),
                Stat(level: 2, maxHp: 120, attack: 13, defence: 7),
                Stat(level: 3, maxHp: 140, attack: 16, defence: 9),
            ],
            [
                new LevelExpData { Level = 1, NeedExp = 100 },
                new LevelExpData { Level = 2, NeedExp = 240 },
                new LevelExpData { Level = 3, NeedExp = 0 },
            ]);

        return catalog;
    }

    private static ClassStatData Stat(int level, int maxHp, int attack, int defence) => new()
    {
        ClassCode = (byte)CharacterClassCode.Warrior,
        Level = level,
        MaxHp = maxHp,
        Attack = attack,
        Defence = defence,
        MoveSpeed = 240f,
        AttackRange = 80f,
        AttackCooldownMs = 600,
    };

    public static NpcTypeCatalog NpcTypes()
    {
        var catalog = new NpcTypeCatalog();
        catalog.Load(
            [
                new NpcTypeData
                {
                    NpcTypeId = 1, Name = "슬라임", MaxHp = 30, Attack = 5, Defence = 1,
                    ExpReward = 25, GoldReward = 3, RespawnMs = 5000, AttackCooldownMs = 1000,
                },
            ],
            [new DropEntryData { NpcTypeId = 1, ItemCode = 3001, Permille = 1000 }]);

        return catalog;
    }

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
        => new() { MapId = 1, PositionX = x, PositionY = y, Level = level, LearnedSkillIds = [1, 2, 3, 4, 5] };

    public static PlayerState Player(TimeProvider time, float x = 1312f, float y = 896f, int level = 3)
        => new(Admission(), Runtime(x, y, level), Stats(), time);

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
