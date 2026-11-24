using GatewayServer;
using GatewayServer.Networking;
using Microsoft.Extensions.Options;
using Xunit;

namespace UnitTests;

public class ClientAddressGuardTests
{
    [Fact]
    public void 한_주소의_동시_연결은_상한까지만_받고_닫히면_자리가_돌아온다()
    {
        var guard = Create(maxConnections: 2, maxHandshakes: 100, new ManualClock());

        Assert.True(guard.TryAcquire("1.1.1.1"));
        Assert.True(guard.TryAcquire("1.1.1.1"));
        Assert.False(guard.TryAcquire("1.1.1.1"));
        Assert.True(guard.TryAcquire("2.2.2.2"));

        guard.Release("1.1.1.1");
        Assert.True(guard.TryAcquire("1.1.1.1"));

        // 거절된 시도가 카운트를 남기지 않았어야 한다: 둘이 닫히면 다시 둘을 받는다.
        guard.Release("1.1.1.1");
        guard.Release("1.1.1.1");
        Assert.True(guard.TryAcquire("1.1.1.1"));
        Assert.True(guard.TryAcquire("1.1.1.1"));
    }

    [Fact]
    public void 손교환은_1분_창_안에서_상한까지만_받는다()
    {
        var clock = new ManualClock();
        var guard = Create(maxConnections: 10, maxHandshakes: 3, clock);

        Assert.True(guard.AllowHandshake("1.1.1.1"));
        Assert.True(guard.AllowHandshake("1.1.1.1"));
        Assert.True(guard.AllowHandshake("1.1.1.1"));
        Assert.False(guard.AllowHandshake("1.1.1.1"));
        Assert.True(guard.AllowHandshake("2.2.2.2"));

        clock.Advance(TimeSpan.FromSeconds(61));
        Assert.True(guard.AllowHandshake("1.1.1.1"));
    }

    private static ClientAddressGuard Create(int maxConnections, int maxHandshakes, TimeProvider time)
        => new(Options.Create(new GatewayOptions
        {
            MaxConnectionsPerAddress = maxConnections, MaxHandshakesPerAddressPerMinute = maxHandshakes,
        }), time);

    private sealed class ManualClock : TimeProvider
    {
        private DateTimeOffset _now = DateTimeOffset.UtcNow;

        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan span) => _now += span;
    }
}
