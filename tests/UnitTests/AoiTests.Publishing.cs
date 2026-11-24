using FieldServer.World;
using Microsoft.Extensions.Time.Testing;
using SharedProtocol;
using Xunit;

namespace UnitTests;

/// <summary>"무엇을 보내는가" — Enter·Delta·Leave가 어느 주기에 무엇을 싣고 나가는지 본다.</summary>
public partial class AoiTests
{
    [Fact]
    public void 큐에_못_실린_Enter는_다음_주기에_다시_나간다()
    {
        var options = Options();
        var time = new FakeTimeProvider();
        var world = NewWorld(options, time);
        var publisher = new AoiPublisher(world, options);
        var sink = new RecordingSink();
        var viewer = Add(world, characterId: 1, x: 1312, y: 896);
        Add(world, characterId: 2, x: 1400, y: 900);

        // 큐가 가득 차 Enter를 버렸다. "보냈다"는 기억이 남으면 이후 Delta만 가서 상대는 영영 안 보인다.
        sink.Reject = true;
        publisher.Publish(viewer, cycle: 1, tick: 1, time.GetTimestamp(), sink);
        sink.Reject = false;
        publisher.Publish(viewer, cycle: 2, tick: 2, time.GetTimestamp(), sink);

        var enter = Assert.Single(sink.Enters);
        Assert.Equal([1L, 2L], enter.Players.Select(player => player.CharacterId).Order());
    }

    [Fact]
    public void 처음_보이면_Enter_계속_보이며_움직이면_Delta_벗어나면_Leave가_나간다()
    {
        var options = Options();
        var time = new FakeTimeProvider();
        var world = NewWorld(options, time);
        var publisher = new AoiPublisher(world, options);
        var sink = new RecordingSink();

        var viewer = Add(world, characterId: 1, x: 1312, y: 896);
        var other = Add(world, characterId: 2, x: 1400, y: 900);

        // 1) 처음 보는 상대는 전체 상태로 온다.
        publisher.Publish(viewer, cycle: 1, tick: 1, time.GetTimestamp(), sink);

        var enter = Assert.Single(sink.Enters);
        Assert.Equal([1L, 2L], enter.Players.Select(player => player.CharacterId).Order());
        Assert.Empty(sink.Leaves);

        // 2) 움직이면 바뀐 것만 온다. 상태(HP·레벨·생사·버프)는 바뀌지 않았으니 실리지 않는다.
        sink.Clear();
        other.MoveTo(1450, 900);
        world.Reposition(other);
        publisher.Publish(viewer, cycle: 2, tick: 2, time.GetTimestamp(), sink);

        Assert.Empty(sink.Enters);
        var delta = Assert.Single(sink.Deltas);
        var moved = Assert.Single(delta.Players, player => player.CharacterId == 2);
        Assert.Equal(WorldCoordinate.Encode(1450f), moved.X);
        Assert.Null(moved.State);

        // 3) 시야 밖으로 나가면 ID만 온다.
        sink.Clear();
        other.MoveTo(5000, 3500);
        world.Reposition(other);
        publisher.Publish(viewer, cycle: 3, tick: 3, time.GetTimestamp(), sink);

        Assert.Equal([2L], Assert.Single(sink.Leaves).Players);
        Assert.DoesNotContain(sink.Deltas.SelectMany(delta => delta.Players), player => player.CharacterId == 2);
    }

    [Fact]
    public void 바뀐_것이_없어도_Delta는_매_주기_나간다()
    {
        // 클라이언트 예측 보정이 이 패킷의 LastProcessedInputSequence를 기준으로 삼기 때문이다.
        var options = Options();
        var time = new FakeTimeProvider();
        var world = NewWorld(options, time);
        var publisher = new AoiPublisher(world, options);
        var sink = new RecordingSink();
        var viewer = Add(world, characterId: 1, x: 1312, y: 896);

        publisher.Publish(viewer, cycle: 1, tick: 1, time.GetTimestamp(), sink);
        sink.Clear();
        publisher.Publish(viewer, cycle: 2, tick: 2, time.GetTimestamp(), sink);

        var delta = Assert.Single(sink.Deltas);
        Assert.Empty(delta.Players);
        Assert.Equal(1312f, delta.SelfX);
    }

    [Fact]
    public void 상태가_바뀌면_Delta에_상태_묶음이_함께_실린다()
    {
        var options = Options();
        var time = new FakeTimeProvider();
        var world = NewWorld(options, time);
        var publisher = new AoiPublisher(world, options);
        var sink = new RecordingSink();
        var viewer = Add(world, characterId: 1, x: 1312, y: 896);
        var other = Add(world, characterId: 2, x: 1400, y: 900);

        publisher.Publish(viewer, cycle: 1, tick: 1, time.GetTimestamp(), sink);
        sink.Clear();

        other.ApplyDamage(10, nowUnixMs: 1000, out _);
        publisher.Publish(viewer, cycle: 2, tick: 2, time.GetTimestamp(), sink);

        var changed = Assert.Single(Assert.Single(sink.Deltas).Players, player => player.CharacterId == 2);
        Assert.NotNull(changed.State);
        Assert.Equal(other.Hp, changed.State.Hp);
        Assert.False(changed.State.Dead);
    }

    [Fact]
    public void 재접속하면_시야를_비워_다음_주기에_전부_Enter로_다시_보낸다()
    {
        // 클라이언트는 새 연결이라 아무것도 모른다. 서버가 기억을 비워야 화면이 다시 채워진다.
        var options = Options();
        var time = new FakeTimeProvider();
        var world = NewWorld(options, time);
        var publisher = new AoiPublisher(world, options);
        var sink = new RecordingSink();
        var viewer = Add(world, characterId: 1, x: 1312, y: 896);
        Add(world, characterId: 2, x: 1400, y: 900);

        publisher.Publish(viewer, cycle: 1, tick: 1, time.GetTimestamp(), sink);
        sink.Clear();
        viewer.Vision.Reset();
        publisher.Publish(viewer, cycle: 2, tick: 2, time.GetTimestamp(), sink);

        Assert.Equal(2, Assert.Single(sink.Enters).Players.Length);
    }
}
