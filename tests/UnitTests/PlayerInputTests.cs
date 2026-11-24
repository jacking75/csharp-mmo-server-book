using Microsoft.Extensions.Time.Testing;
using SharedProtocol;
using Xunit;

namespace UnitTests;

/// <summary>이동 입력은 서버가 순번과 빈도를 검사한다. 클라이언트가 보낸 값을 그대로 믿지 않는다.</summary>
public class PlayerInputTests
{
    private static MoveInput Input(uint sequence) => new() { Sequence = sequence, DirectionX = 1 };

    [Fact]
    public void SetInput_순번이_커져야_받는다()
    {
        var time = new FakeTimeProvider();
        var player = FieldFixtures.Player(time);
        var now = time.GetTimestamp();

        Assert.True(player.SetInput(Input(5), now));
        Assert.False(player.SetInput(Input(5), now));
        Assert.False(player.SetInput(Input(4), now));
        Assert.Equal(5u, player.LastInputSequence);

        Assert.True(player.SetInput(Input(6), now));
        Assert.Equal(6u, player.LastInputSequence);
    }

    [Fact]
    public void SetInput이_받은_입력은_이상_탐지로_기록된다()
    {
        var time = new FakeTimeProvider();
        var player = FieldFixtures.Player(time);

        // 매크로처럼 정확히 50ms마다 보낸다(초당 20번이라 빈도 한도에는 걸리지 않는다).
        for (uint sequence = 1; sequence <= 128; sequence++)
        {
            Assert.True(player.SetInput(Input(sequence), time.GetTimestamp()));
            time.Advance(TimeSpan.FromMilliseconds(50));
        }

        Assert.True(player.Anomalies.TryTakeRaised(out var kind));
        Assert.Equal("input-cadence", kind);
    }

    [Fact]
    public void SetInput_1초에_30번까지만_받는다()
    {
        var time = new FakeTimeProvider();
        var player = FieldFixtures.Player(time);
        var now = time.GetTimestamp();

        for (uint sequence = 1; sequence <= 30; sequence++)
        {
            Assert.True(player.SetInput(Input(sequence), now));
        }

        Assert.False(player.SetInput(Input(31), now));
        Assert.Equal(30u, player.LastInputSequence);
    }

    [Fact]
    public void SetInput_1초가_지나면_횟수가_초기화된다()
    {
        var time = new FakeTimeProvider();
        var player = FieldFixtures.Player(time);

        for (uint sequence = 1; sequence <= 30; sequence++)
        {
            player.SetInput(Input(sequence), time.GetTimestamp());
        }

        time.Advance(TimeSpan.FromSeconds(1));

        Assert.True(player.SetInput(Input(31), time.GetTimestamp()));
    }

    [Fact]
    public void SetInput_빈도_위반이_3번_쌓이면_이동이_차단된다()
    {
        var time = new FakeTimeProvider();
        var player = FieldFixtures.Player(time);
        uint sequence = 1;

        for (var violation = 0; violation < 3; violation++)
        {
            var now = time.GetTimestamp();
            for (var count = 0; count <= 30; count++)
            {
                player.SetInput(Input(sequence++), now);
            }

            time.Advance(TimeSpan.FromSeconds(1));
        }

        Assert.True(player.MovementBlocked);
        Assert.False(player.SetInput(Input(sequence), time.GetTimestamp()));
    }
}
