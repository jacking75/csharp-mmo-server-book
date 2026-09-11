using FieldServer.World;
using Microsoft.Extensions.Time.Testing;
using SharedProtocol;
using Xunit;

namespace UnitTests;

/// <summary>
/// 성장(G04)과 스킬 습득(G06)은 서버가 계산한 결과를 캐릭터가 그대로 받는 구조다.
/// 여기서는 받은 결과가 능력치·스킬 사용 가능 여부에 어떻게 반영되는지 본다.
/// </summary>
public class ProgressionTests
{
    private static CombatRewardData Reward(int level, long exp, long gold, bool leveledUp, params int[] learned) => new()
    {
        Level = level, Exp = exp, Gold = gold, LeveledUp = leveledUp, LearnedSkillIds = [.. learned],
    };

    [Fact]
    public void 레벨업하면_능력치가_새_레벨_행으로_바뀌고_HP가_가득_찬다()
    {
        var player = FieldFixtures.Player(new FakeTimeProvider(), level: 1);
        player.ApplyDamage(50, nowUnixMs: 1000, out _);
        Assert.Equal(50, player.Hp);

        player.ApplyReward(Reward(level: 2, exp: 10, gold: 3, leveledUp: true));

        Assert.Equal(2, player.Level);
        Assert.Equal(120, player.MaxHp);
        Assert.Equal(120, player.Hp);
        Assert.Equal(13, player.Attack);
        Assert.Equal(3, player.Gold);
    }

    [Fact]
    public void 레벨이_그대로면_HP를_채워_주지_않는다()
    {
        var player = FieldFixtures.Player(new FakeTimeProvider(), level: 1);
        player.ApplyDamage(50, nowUnixMs: 1000, out _);

        player.ApplyReward(Reward(level: 1, exp: 25, gold: 3, leveledUp: false));

        Assert.Equal(50, player.Hp);
        Assert.Equal(25, player.Exp);
    }

    [Fact]
    public void 죽은_채로_보상을_받아도_되살아나지는_않는다()
    {
        var player = FieldFixtures.Player(new FakeTimeProvider(), level: 1);
        player.ApplyDamage(1000, nowUnixMs: 1000, out _);

        player.ApplyReward(Reward(level: 2, exp: 0, gold: 0, leveledUp: true));

        Assert.True(player.Dead);
        Assert.Equal(0, player.Hp);
    }

    [Fact]
    public void 다음_레벨까지_필요한_경험치는_표에서_오고_최고_레벨이면_0이다()
    {
        var time = new FakeTimeProvider();

        Assert.Equal(100, FieldFixtures.Player(time, level: 1).NeedExp);
        Assert.Equal(240, FieldFixtures.Player(time, level: 2).NeedExp);
        Assert.Equal(0, FieldFixtures.Player(time, level: 3).NeedExp);
    }

    [Fact]
    public void 습득하지_않은_스킬은_직업_레벨이_맞아도_쓸_수_없다()
    {
        var runtime = FieldFixtures.Runtime(level: 3);
        runtime.LearnedSkillIds = [1001];
        var player = new PlayerState(FieldFixtures.Admission(), runtime, FieldFixtures.Stats(), new FakeTimeProvider());

        Assert.True(player.HasLearned(1001));
        Assert.False(player.HasLearned(1002));
    }

    [Fact]
    public void 레벨업_보상에_담겨_온_스킬이_습득_목록에_들어간다()
    {
        var runtime = FieldFixtures.Runtime(level: 1);
        runtime.LearnedSkillIds = [1001];
        var player = new PlayerState(FieldFixtures.Admission(), runtime, FieldFixtures.Stats(), new FakeTimeProvider());

        player.ApplyReward(Reward(level: 2, exp: 0, gold: 0, leveledUp: true, 1002, 1003));

        Assert.True(player.HasLearned(1002));
        Assert.True(player.HasLearned(1003));
        Assert.Equal(3, player.LearnedSkills.Count);
    }

    [Fact]
    public void 스킬_목록은_습득한_것만_돌려준다()
    {
        var catalog = new SkillCatalog();
        catalog.Load(
        [
            new SkillData { SkillId = 1001, Name = "강타", RequiredLevel = 1 },
            new SkillData { SkillId = 1002, Name = "전투 함성", RequiredLevel = 1 },
        ]);

        var learned = catalog.Learned([1002]);

        Assert.Equal(1002, Assert.Single(learned).SkillId);
    }

    [Fact]
    public void 처치_멱등키는_같은_죽음이면_같고_다음_죽음이면_다르다()
    {
        var first = FieldRuntime.KillRequestId(1, 101, 1);

        Assert.Equal(first, FieldRuntime.KillRequestId(1, 101, 1));
        Assert.NotEqual(first, FieldRuntime.KillRequestId(1, 101, 2));
        Assert.NotEqual(first, FieldRuntime.KillRequestId(2, 101, 1));
        Assert.NotEqual(FieldRuntime.KillRequestId(1, 101, 1, 10, 1), FieldRuntime.KillRequestId(1, 101, 1, 11, 1));
        Assert.NotEqual(FieldRuntime.KillRequestId(1, 101, 1, 10, 1), FieldRuntime.KillRequestId(1, 101, 1, 10, 2));
        // OperationReceipt.RequestId는 32자리다. 기존 영수증 구조를 그대로 재사용한다.
        Assert.True(Guid.TryParseExact(first, "N", out _));
    }
}
