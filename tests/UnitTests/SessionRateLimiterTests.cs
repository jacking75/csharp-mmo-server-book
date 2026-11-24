using GatewayServer;
using GatewayServer.Networking;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using SharedProtocol;
using Xunit;

namespace UnitTests;

/// <summary>
/// 세션 유입 제한. 끊는 기준이 "짧은 시간 안에 계속 넘치는가"인지를 확인한다 —
/// 위반을 수명 내내 누적하면 오래 접속한 정상 사용자가 언젠가 끊긴다.
/// </summary>
public class SessionRateLimiterTests
{
    private static (SessionRateLimiter Limiter, FakeTimeProvider Time) Create()
    {
        var time = new FakeTimeProvider();
        var options = new GatewayOptions
        {
            ActionRatePerSecond = 1, RateLimitViolationsBeforeClose = 3, RateLimitViolationWindowSeconds = 10,
        };
        var limiter = new SessionRateLimiter(Options.Create(options), time, new GatewayMetrics(), NullLogger<SessionRateLimiter>.Instance);

        return (limiter, time);
    }

    [Fact]
    public void Gateway_이동_한도는_Field_입력_한도를_넘지_않는다()
    {
        // 넘으면 Gateway를 통과한 정상 입력이 Field에서 위반으로 쌓여 이동이 영구 차단된다.
        Assert.True(new GatewayOptions().MoveInputRatePerSecond <= FieldServer.World.PlayerState.MaxInputsPerSecond);
    }

    [Fact]
    public void 창_안에서_계속_넘치면_끊는다()
    {
        var (limiter, _) = Create();

        Assert.True(limiter.Allow("s", (ushort)PacketId.AttackNpcRequest));
        for (var i = 0; i < 3; i++)
        {
            Assert.False(limiter.Allow("s", (ushort)PacketId.AttackNpcRequest));
        }

        Assert.True(limiter.ShouldClose("s"));
    }

    [Fact]
    public void 띄엄띄엄_넘친_위반은_누적되지_않는다()
    {
        var (limiter, time) = Create();

        for (var burst = 0; burst < 5; burst++)
        {
            Assert.True(limiter.Allow("s", (ushort)PacketId.AttackNpcRequest));
            Assert.False(limiter.Allow("s", (ushort)PacketId.AttackNpcRequest));
            time.Advance(TimeSpan.FromSeconds(11));
        }

        Assert.False(limiter.ShouldClose("s"));
    }
}
