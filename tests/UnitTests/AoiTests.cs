using FieldServer;
using FieldServer.World;
using MemoryPack;
using Microsoft.Extensions.Time.Testing;
using SharedProtocol;
using Xunit;

namespace UnitTests;

/// <summary>
/// 관심 영역(AOI)이 실제로 시야를 좁히는지, 그리고 Enter·Delta·Leave가 규칙대로 나오는지 본다.
/// 여기서 확인하는 것은 "무엇이 보이는가"와 "무엇을 보내는가"의 두 가지다.
/// </summary>
public class AoiTests
{
    // 섹터 512픽셀, 반경 1이면 시야는 3×3 섹터, 곧 한 변 1,536픽셀짜리 상자다.
    private static FieldOptions Options() => new()
    {
        WorldId = 1, ChannelId = 1, MapId = 1, SpawnX = 1312, SpawnY = 896, MaxCharacters = 200,
        LeaseSeconds = 15, CleanupIntervalSeconds = 1, ServedMapIds = [1, 2],
        DbWorkerUrl = "http://127.0.0.1:11801/", DbWorkerInternalKey = "test-key",
        SectorSize = 512, AoiRadius = 1, NearRadius = 640, GameTcpPort = 11601,
    };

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
    public void 시야는_같은_맵의_캐릭터만_담는다()
    {
        var options = Options();
        var world = NewWorld(options);
        Add(world, characterId: 1, x: 640, y: 512, mapId: 1);
        Add(world, characterId: 2, x: 640, y: 512, mapId: 2);   // 좌표는 같지만 다른 맵

        Assert.DoesNotContain(2L, Visible(world, options, viewerCharacterId: 1));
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

    private static FieldWorld NewWorld(FieldOptions options, FakeTimeProvider? time = null)
        => new(FieldFixtures.Stats(), FieldFixtures.NpcTypes(), time ?? new FakeTimeProvider(), options);

    private static PlayerState Add(FieldWorld world, long characterId, float x, float y, int mapId = 1)
    {
        var admission = FieldFixtures.Admission();
        admission.AdmissionId = $"admission-{characterId}";
        admission.SessionId = $"session-{characterId}";
        admission.AccountId = characterId;
        admission.CharacterId = characterId;
        admission.MapId = mapId;
        Assert.True(world.TryAdd(admission, new RuntimeData { MapId = mapId, PositionX = x, PositionY = y, Level = 3, LearnedSkillIds = [] }));
        Assert.True(world.TryGetByCharacter(characterId, out var player));
        return player;
    }

    private static HashSet<long> Visible(FieldWorld world, FieldOptions options, long viewerCharacterId)
    {
        Assert.True(world.TryGetByCharacter(viewerCharacterId, out var viewer));
        var players = new HashSet<long>();
        var npcs = new HashSet<long>();
        world.CollectVisible(viewer, options.AoiRadius, players, npcs);
        return players;
    }

    /// <summary>
    /// Field 루프가 하는 것과 같은 방식으로 직렬화한 뒤 되읽는다.
    ///
    /// 객체를 그대로 받아 보면 통과하지만 실제로는 빈 패킷이 나가는 결함을 한 번 겪었다.
    /// MemoryPack은 컴파일 시점 타입으로 직렬화하므로 싣는 자리에서 타입이 <c>PacketBase</c>로 좁아지면
    /// 파생 필드가 전부 빠진다. 그래서 여기서도 반드시 바이트를 거쳐 확인한다.
    /// </summary>
    private sealed class RecordingSink : IAoiPacketSink
    {
        public List<EntityEnter> Enters { get; } = [];
        public List<EntityDelta> Deltas { get; } = [];
        public List<EntityLeave> Leaves { get; } = [];

        /// <summary>true 이면 이후 패킷을 큐가 가득 찬 것처럼 버린다.</summary>
        public bool Reject { get; set; }

        public bool QueueAoiPacket<T>(PlayerState viewer, T message, PacketId id) where T : PacketBase
        {
            if (Reject) return false;
            var packet = MemoryPackSerializer.Serialize(message);
            PacketHeader.Write(packet, id);
            Assert.True(packet.Length <= PacketHeader.MaxFrameSize, $"{id} 패킷이 프레임 상한을 넘었다: {packet.Length}B");

            switch (id)
            {
                case PacketId.EntityEnter: Enters.Add(Read<EntityEnter>(packet)); break;
                case PacketId.EntityDelta: Deltas.Add(Read<EntityDelta>(packet)); break;
                case PacketId.EntityLeave: Leaves.Add(Read<EntityLeave>(packet)); break;
            }

            return true;
        }

        private static TPacket Read<TPacket>(byte[] packet) where TPacket : PacketBase
            => MemoryPackSerializer.Deserialize<TPacket>(packet) ?? throw new InvalidOperationException($"{typeof(TPacket).Name} 역직렬화에 실패했다.");

        public void Clear()
        {
            Enters.Clear();
            Deltas.Clear();
            Leaves.Clear();
        }
    }
}
