using FieldServer.World;
using Microsoft.Extensions.Time.Testing;
using SharedProtocol;
using Xunit;

namespace UnitTests;

/// <summary>
/// 성장 표와 스킬 습득 여부가 캐릭터에 어떻게 반영되는지 본다. 보상으로 레벨이 오르는 경우는 EconomyLedgerTests가 본다.
/// </summary>
public class ProgressionTests
{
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
