using FieldServer.World;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace UnitTests;

/// <summary>
/// 치팅 탐지의 기초. 여기서 확인하는 것은 "신호를 올리는가"이지 "제재하는가"가 아니다 —
/// 제재는 하지 않는 것이 설계다.
/// </summary>
public class AnomalyWatchTests
{
    [Fact]
    public void 입력_간격이_지나치게_고르면_신호를_올린다()
    {
        var time = new FakeTimeProvider();
        var watch = new AnomalyWatch(time);

        // 매크로처럼 정확히 50ms마다 누른다.
        for (var index = 0; index < 128; index++)
        {
            watch.RecordInput(time.GetTimestamp());
            time.Advance(TimeSpan.FromMilliseconds(50));
        }

        Assert.True(watch.TryTakeRaised(out var kind));
        Assert.Equal("input-cadence", kind);
    }

    [Fact]
    public void 사람처럼_들쭉날쭉한_입력에는_신호를_올리지_않는다()
    {
        var time = new FakeTimeProvider();
        var watch = new AnomalyWatch(time);
        var random = new Random(17);

        for (var index = 0; index < 128; index++)
        {
            watch.RecordInput(time.GetTimestamp());
            time.Advance(TimeSpan.FromMilliseconds(random.Next(50, 101)));
        }

        Assert.False(watch.TryTakeRaised(out _));
    }

    [Fact]
    public void 같은_신호는_한_번만_알린다()
    {
        var time = new FakeTimeProvider();
        var watch = new AnomalyWatch(time);

        // 1분 안에 사거리 밖 공격을 계속 보낸다.
        for (var index = 0; index < 200; index++)
        {
            watch.RecordRejectedAttack(time.GetTimestamp());
        }

        Assert.True(watch.TryTakeRaised(out var kind));
        Assert.Equal("invalid-attack", kind);
        Assert.False(watch.TryTakeRaised(out _));
    }
}
