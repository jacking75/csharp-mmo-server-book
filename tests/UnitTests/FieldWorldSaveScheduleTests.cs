using FieldServer;
using FieldServer.Infrastructure;
using FieldServer.World;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace UnitTests;

/// <summary>주기 저장의 위상을 캐릭터마다 나누되, lease 갱신 주기는 유지한다(R01).</summary>
public class FieldWorldSaveScheduleTests
{
    private static readonly TimeSpan SaveInterval = TimeSpan.FromSeconds(5);

    [Fact]
    public void 연속_캐릭터의_첫_저장은_어느_50ms_창에도_20명_이상_몰리지_않는다()
    {
        var buckets = Enumerable.Range(1, 200)
            .Select(id => (int)(PlayerState.SaveOffset(id, SaveInterval).TotalMilliseconds / 50))
            .GroupBy(bucket => bucket)
            .Select(group => group.Count());

        Assert.All(buckets, count => Assert.InRange(count, 1, 19));
    }

    [Fact]
    public void 저장_시각_전에는_비어_있고_시각이_되면_한_번만_고른다()
    {
        var (world, time, request) = World(characterId: 1);
        var due = new List<(PlayerState Player, PlayerSave Save)>();

        world.CollectDueSaves(time.GetTimestamp(), due);
        Assert.Empty(due);

        time.Advance(PlayerState.SaveOffset(request.CharacterId, SaveInterval));
        world.CollectDueSaves(time.GetTimestamp(), due);
        Assert.Single(due);

        due.Clear();
        world.CollectDueSaves(time.GetTimestamp(), due);
        Assert.Empty(due);
    }

    [Fact]
    public void 저장이_완료되면_그_뒤_정확히_한_주기마다_다시_고른다()
    {
        var (world, time, request) = World(characterId: 1);
        var due = new List<(PlayerState Player, PlayerSave Save)>();

        time.Advance(PlayerState.SaveOffset(request.CharacterId, SaveInterval));
        world.CollectDueSaves(time.GetTimestamp(), due);
        var first = Assert.Single(due);
        first.Player.Saved(FieldFixtures.Runtime(), first.Save);

        due.Clear();
        time.Advance(SaveInterval - TimeSpan.FromMilliseconds(1));
        world.CollectDueSaves(time.GetTimestamp(), due);
        Assert.Empty(due);

        time.Advance(TimeSpan.FromMilliseconds(1));
        world.CollectDueSaves(time.GetTimestamp(), due);
        Assert.Single(due);
    }

    private static (FieldWorld World, FakeTimeProvider Time, SharedProtocol.FieldJoinRequest Request) World(long characterId)
    {
        var time = new FakeTimeProvider();
        var world = new FieldWorld(FieldFixtures.Stats(), FieldFixtures.NpcTypes(), time, new FieldOptions { SaveIntervalSeconds = 5 });
        var request = FieldFixtures.Admission();
        request.AdmissionId = $"admission-{characterId}";
        request.CharacterId = characterId;
        Assert.True(world.TryAdd(request, FieldFixtures.Runtime()));
        return (world, time, request);
    }
}
