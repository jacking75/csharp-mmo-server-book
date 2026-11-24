using FieldServer.World;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace UnitTests;

/// <summary>"무엇이 보이는가" — 섹터 반경·맵·인원 상한이 시야를 어떻게 좁히는지 본다.</summary>
public partial class AoiTests
{
    [Fact]
    public void 시야는_섹터_반경_안의_캐릭터만_담는다()
    {
        var options = Options();
        var world = NewWorld(options);
        Add(world, characterId: 1, x: 1312, y: 896);
        Add(world, characterId: 2, x: 1400, y: 900);   // 같은 섹터
        Add(world, characterId: 3, x: 4000, y: 3000);  // 멀리 떨어진 섹터

        var visible = Visible(world, options, viewerCharacterId: 1);

        Assert.Contains(1L, visible);
        Assert.Contains(2L, visible);
        Assert.DoesNotContain(3L, visible);
    }

    [Fact]
    public void 시야는_같은_맵의_캐릭터만_담는다()
    {
        var options = Options();
        var world = NewWorld(options);
        Add(world, characterId: 1, x: 640, y: 512, mapId: 1);
        Add(world, characterId: 2, x: 640, y: 512, mapId: 2);   // 좌표는 같지만 다른 맵

        Assert.DoesNotContain(2L, Visible(world, options, viewerCharacterId: 1));
    }

    [Fact]
    public void 시야_인원_상한을_넘으면_가까운_캐릭터만_남긴다()
    {
        var options = Options();
        options.MaxVisiblePlayers = 2;
        var time = new FakeTimeProvider();
        var world = NewWorld(options, time);
        var publisher = new AoiPublisher(world, options);
        var sink = new RecordingSink();
        var viewer = Add(world, characterId: 1, x: 1312, y: 896);
        Add(world, characterId: 2, x: 1330, y: 896);
        Add(world, characterId: 3, x: 1360, y: 896);
        Add(world, characterId: 4, x: 1500, y: 896);   // 같은 시야 안이지만 가장 멀다

        publisher.Publish(viewer, cycle: 1, tick: 1, time.GetTimestamp(), sink);

        // 자기 자신은 상한과 상관없이 늘 보인다.
        Assert.Equal([1L, 2L, 3L], Assert.Single(sink.Enters).Players.Select(player => player.CharacterId).Order());
    }

    [Fact]
    public void 시야_인원_상한의_경계에서는_이미_보던_캐릭터를_유지한다()
    {
        var options = Options();
        options.MaxVisiblePlayers = 1;
        var time = new FakeTimeProvider();
        var world = NewWorld(options, time);
        var publisher = new AoiPublisher(world, options);
        var sink = new RecordingSink();
        var viewer = Add(world, characterId: 1, x: 1312, y: 896);
        var seen = Add(world, characterId: 2, x: 1412, y: 896);
        publisher.Publish(viewer, cycle: 1, tick: 1, time.GetTimestamp(), sink);

        // 새 캐릭터가 아주 조금 더 가깝다. 이것만으로 바꾸면 경계에서 Leave·Enter가 주기마다 번갈아 나간다.
        Add(world, characterId: 3, x: 1407, y: 896);
        sink.Clear();
        publisher.Publish(viewer, cycle: 2, tick: 2, time.GetTimestamp(), sink);

        Assert.Empty(sink.Enters);
        Assert.Empty(sink.Leaves);
        Assert.True(viewer.Vision.Players.ContainsKey(seen.Admission.CharacterId));
    }
}
