using System;
using System.Collections.Generic;

using Microsoft.Extensions.Time.Testing;

using SharedDiscovery;

using Xunit;

namespace UnitTests;

/// <summary>
/// 증설·축소 판단의 계약.
///
/// 여기서 보는 것은 "언제 움직이는가"가 아니라 <b>언제 움직이지 않는가</b>에 더 가깝다.
/// 자동 판단이 실제로 쓸모없어지는 이유는 대개 너무 자주 움직여서다 — 한 번 튄 값에 반응하고,
/// 방금 늘린 것을 곧바로 줄이고, 사람이 남아 있는 채널을 내린다.
/// </summary>
public class ScalingAdvisorTests
{
    private static readonly ScalingPolicy Policy = new()
    {
        HighWatermark = 0.8, LowWatermark = 0.25, SamplesToAct = 3, CooldownSeconds = 300, IntervalSeconds = 15,
    };

    [Fact]
    public void 한_번_차올랐다고_늘리지_않는다()
    {
        var advisor = NewAdvisor(out _);
        var full = Channels((1, 180, 200));

        Assert.Equal(ScalingAction.None, advisor.Evaluate(1, full).Action);
        Assert.Equal(ScalingAction.None, advisor.Evaluate(1, full).Action);

        // 세 번 연속이어야 움직인다. 순간적으로 몰린 것과 계속 차 있는 것은 다른 사건이다.
        Assert.Equal(ScalingAction.ScaleOut, advisor.Evaluate(1, full).Action);
    }

    [Fact]
    public void 중간에_내려가면_다시_센다()
    {
        var advisor = NewAdvisor(out _);

        advisor.Evaluate(1, Channels((1, 180, 200)));
        advisor.Evaluate(1, Channels((1, 180, 200)));
        advisor.Evaluate(1, Channels((1, 100, 200)));

        Assert.Equal(ScalingAction.None, advisor.Evaluate(1, Channels((1, 180, 200))).Action);
    }

    [Fact]
    public void 늘린_채널_번호는_지금_가장_큰_번호_다음이다()
    {
        var advisor = NewAdvisor(out _);
        var full = Channels((1, 180, 200), (3, 180, 200));

        advisor.Evaluate(1, full);
        advisor.Evaluate(1, full);
        var decision = advisor.Evaluate(1, full);

        Assert.Equal(ScalingAction.ScaleOut, decision.Action);
        Assert.Equal(4, decision.ChannelId);
    }

    [Fact]
    public void 움직인_직후에는_쉰다()
    {
        var advisor = NewAdvisor(out var time);
        var full = Channels((1, 180, 200));
        for (var index = 0; index < 3; index++)
        {
            advisor.Evaluate(1, full);
        }

        // 쿨다운 안에서는 아무리 차 있어도 다시 움직이지 않는다.
        for (var index = 0; index < 5; index++)
        {
            Assert.Equal(ScalingAction.None, advisor.Evaluate(1, full).Action);
        }

        time.Advance(TimeSpan.FromSeconds(Policy.CooldownSeconds + 1));
        advisor.Evaluate(1, full);
        advisor.Evaluate(1, full);

        Assert.Equal(ScalingAction.ScaleOut, advisor.Evaluate(1, full).Action);
    }

    [Fact]
    public void 비어_있는_채널만_내린다()
    {
        var advisor = NewAdvisor(out _);
        // 전체는 한산하지만 두 채널 모두 사람이 남아 있다. 내리면 그 사람들이 튕긴다.
        var quiet = Channels((1, 20, 200), (2, 20, 200));
        for (var index = 0; index < 5; index++)
        {
            Assert.Equal(ScalingAction.None, advisor.Evaluate(1, quiet).Action);
        }

        // 한산한 상태는 이미 충분히 이어졌다. 비는 순간 곧바로 내린다.
        var decision = advisor.Evaluate(1, Channels((1, 40, 200), (2, 0, 200)));

        Assert.Equal(ScalingAction.ScaleIn, decision.Action);
        Assert.Equal(2, decision.ChannelId);
        Assert.Equal("field-ch2", decision.ServiceId);
    }

    [Fact]
    public void 채널이_하나뿐이면_줄이지_않는다()
    {
        var advisor = NewAdvisor(out _);
        var only = Channels((1, 0, 200));

        for (var index = 0; index < 5; index++)
        {
            Assert.Equal(ScalingAction.None, advisor.Evaluate(1, only).Action);
        }
    }

    [Fact]
    public void 정원이_없으면_판단하지_않는다()
    {
        var advisor = NewAdvisor(out _);

        Assert.Equal(ScalingAction.None, advisor.Evaluate(1, []).Action);
        Assert.Equal(ScalingAction.None, advisor.Evaluate(1, Channels((1, 0, 0))).Action);
    }

    private static ScalingAdvisor NewAdvisor(out FakeTimeProvider time)
    {
        time = new FakeTimeProvider(DateTimeOffset.Parse("2026-09-10T00:00:00Z"));
        return new ScalingAdvisor(Policy, time);
    }

    private static IReadOnlyList<ChannelLoad> Channels(params (int ChannelId, int Characters, int Capacity)[] channels)
        => Array.ConvertAll(channels, channel =>
            new ChannelLoad(1, channel.ChannelId, $"field-ch{channel.ChannelId}", channel.Characters, channel.Capacity));
}
