using FieldServer;
using FieldServer.World;
using MemoryPack;
using Microsoft.Extensions.Time.Testing;
using SharedProtocol;
using Xunit;

namespace UnitTests;

/// <summary>
/// 관심 영역(AOI)이 실제로 시야를 좁히는지, 그리고 Enter·Delta·Leave가 규칙대로 나오는지 본다.
/// 여기서 확인하는 것은 "무엇이 보이는가"(AoiTests.Visibility.cs)와 "무엇을 보내는가"(AoiTests.Publishing.cs)의 두 가지다.
/// </summary>
public partial class AoiTests
{
    // 섹터 512픽셀, 반경 1이면 시야는 3×3 섹터, 곧 한 변 1,536픽셀짜리 상자다.
    private static FieldOptions Options() => new()
    {
        WorldId = 1, ChannelId = 1, MapId = 1, SpawnX = 1312, SpawnY = 896, MaxCharacters = 200,
        LeaseSeconds = 15, CleanupIntervalSeconds = 1, ServedMapIds = [1, 2],
        DbWorkerUrl = "http://127.0.0.1:11801/", DbWorkerInternalKey = "test-key",
        SectorSize = 512, AoiRadius = 1, NearRadius = 640, GameTcpPort = 11601,
    };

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
        var runtime = new RuntimeData { MapId = mapId, PositionX = x, PositionY = y, Level = 3, LearnedSkillIds = [] };

        Assert.True(world.TryAdd(admission, runtime));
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
            if (Reject)
            {
                return false;
            }

            var packet = MemoryPackSerializer.Serialize(message);
            PacketHeader.Write(packet, id);
            Assert.True(packet.Length <= PacketHeader.MaxFrameSize, $"{id} 패킷이 프레임 상한을 넘었다: {packet.Length}B");

            switch (id)
            {
                case PacketId.EntityEnter:
                    Enters.Add(Read<EntityEnter>(packet));
                    break;
                case PacketId.EntityDelta:
                    Deltas.Add(Read<EntityDelta>(packet));
                    break;
                case PacketId.EntityLeave:
                    Leaves.Add(Read<EntityLeave>(packet));
                    break;
            }

            return true;
        }

        private static TPacket Read<TPacket>(byte[] packet) where TPacket : PacketBase
            => MemoryPackSerializer.Deserialize<TPacket>(packet)
                ?? throw new InvalidOperationException($"{typeof(TPacket).Name} 역직렬화에 실패했다.");

        public void Clear()
        {
            Enters.Clear();
            Deltas.Clear();
            Leaves.Clear();
        }
    }
}
