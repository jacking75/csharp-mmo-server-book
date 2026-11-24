using Microsoft.Extensions.Time.Testing;
using SharedObservability;
using Xunit;

namespace UnitTests;

/// <summary>DB 장애 때 요청마다 스택 13줄이 쌓이던 로그 폭주를 막는 제한기. 구간 안에서는 막고, 가린 수를 다음 줄에 싣는다.</summary>
public class LogThrottleTests
{
    [Fact]
    public void PassesOncePerIntervalAndReportsHowManyWereSuppressed()
    {
        var time = new FakeTimeProvider();
        var throttle = new LogThrottle(TimeSpan.FromSeconds(10), time);

        Assert.True(throttle.TryPass("db", out _));
        for (var i = 0; i < 99; i++)
        {
            Assert.False(throttle.TryPass("db", out _));
        }

        Assert.True(throttle.TryPass("other", out _));

        time.Advance(TimeSpan.FromSeconds(10));
        Assert.True(throttle.TryPass("db", out var suppressed));
        Assert.Equal(99, suppressed);
    }
}
