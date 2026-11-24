using MemoryPack;
using SharedProtocol;
using Xunit;

namespace UnitTests;

/// <summary>
/// 프로토콜 호환성 규약과 대역폭 표현 규칙을 지킨다는 것을 코드로 못 박아 둔다.
/// 여기가 깨지면 클라이언트를 강제로 같이 배포해야 한다는 뜻이다.
/// </summary>
public class ProtocolCompatibilityTests
{
    [Fact]
    public void 헤더에는_프로토콜_버전이_실린다()
    {
        var packet = MemoryPackSerializer.Serialize(new MoveInput { Sequence = 7, DirectionX = 1, DirectionY = -1 });
        PacketHeader.Write(packet, PacketId.MoveInput);

        Assert.Equal(PacketHeader.ProtocolVersion, PacketHeader.ReadVersion(packet));
        Assert.Equal((ushort)PacketId.MoveInput, PacketHeader.ReadId(packet));
    }

    [Fact]
    public void 입장_패킷의_끝_필드까지_현재_규약으로_왕복한다()
    {
        // MemoryPackOrder를 명시했으므로 배치가 선언 순서가 아니라 번호로 정해진다.
        // 같은 타입 왕복으로 구버전 호환성을 판단하지 않는다. 구형 DTO 검사는 NpcVisualProtocolTests에 있다.
        var sent = MemoryPackSerializer.Serialize(new FieldEnterResponse
        {
            Result = 0, CharacterId = 42, WorldId = 1, ChannelId = 1, MapId = 1,
            SpawnX = 1312f, SpawnY = 896f, MapDataVersion = 2, ResumeToken = "token",
        });

        var received = MemoryPackSerializer.Deserialize<FieldEnterResponse>(sent);

        Assert.NotNull(received);
        Assert.Equal(42, received.CharacterId);
        Assert.Equal(1312f, received.SpawnX);
        Assert.Equal("token", received.ResumeToken);
    }

    [Fact]
    public void 좌표는_1픽셀_눈금으로_줄여_담고_되돌릴_수_있다()
    {
        Assert.Equal(1312f, WorldCoordinate.Decode(WorldCoordinate.Encode(1312.4f)));
        Assert.Equal(0f, WorldCoordinate.Decode(WorldCoordinate.Encode(-5f)));
        Assert.Equal(WorldCoordinate.MaxPixel, WorldCoordinate.Decode(WorldCoordinate.Encode(999_999f)));
    }

    [Fact]
    public void 방향은_1바이트_각도로_담고_멈추면_마지막_방향을_유지한다()
    {
        var right = WorldCoordinate.EncodeFacing(1f, 0f, previous: 0);
        var down = WorldCoordinate.EncodeFacing(0f, 1f, previous: right);

        Assert.Equal(0, right);
        Assert.Equal(64, down);                                                   // 256등분의 1/4 = 90도
        Assert.Equal(down, WorldCoordinate.EncodeFacing(0f, 0f, previous: down)); // 멈춰도 방향은 유지된다
    }

    [Fact]
    public void 시야_패킷이_빈_배열까지_그대로_되살아난다()
    {
        // MemoryPack은 생성자를 거치지 않고 객체를 만들기도 해서, 쓰이지 않은 멤버가 null로 남을 수 있다.
        // 빈 배열이 null로 되살아나면 받는 쪽이 그것을 순회하다 터진다.
        var packet = MemoryPackSerializer.Serialize(
            new EntityEnter { MapId = 1, RouteEpoch = 2, ServerTick = 3, Players = [], Npcs = [] });
        PacketHeader.Write(packet, PacketId.EntityEnter);

        var received = MemoryPackSerializer.Deserialize<EntityEnter>(packet);

        Assert.NotNull(received);
        Assert.NotNull(received!.Players);
        Assert.NotNull(received.Npcs);
        Assert.Equal(1, received.MapId);
        Assert.Equal(3, received.ServerTick);
    }

    [Fact]
    public void 항목이_담긴_시야_패킷도_헤더를_새긴_뒤_그대로_되살아난다()
    {
        var packet = MemoryPackSerializer.Serialize(new EntityEnter
        {
            MapId = 1, MapDataVersion = 2, RouteEpoch = 5, ServerTick = 9,
            Players =
            [
                new PlayerEnterData { CharacterId = 7, NickName = "T", X = 100, Y = 200, Hp = 10, MaxHp = 20, Level = 1 },
            ],
            Npcs = [new NpcEnterData { NpcId = 3, X = 1, Y = 2, Hp = 4, MaxHp = 5 }],
        });
        PacketHeader.Write(packet, PacketId.EntityEnter);

        var received = MemoryPackSerializer.Deserialize<EntityEnter>(packet);

        Assert.NotNull(received);
        Assert.Equal(7, Assert.Single(received!.Players).CharacterId);
        Assert.Equal(3, Assert.Single(received.Npcs).NpcId);
    }

    [Fact]
    public void 위치만_바뀐_delta는_전체_상태보다_훨씬_작다()
    {
        // AOI 이전 기준선의 캐릭터 한 명분은 88바이트였다.
        // 위치를 뺀 상태를 중첩 객체로 빼고 참조를 null로 두는 것이 이 차이의 근거다 —
        // MemoryPack은 null 참조를 1바이트 표식으로만 적는다. 필드별 nullable로는 줄지 않는다.
        var enter = MemoryPackSerializer.Serialize(new PlayerEnterData
        {
            CharacterId = 1, NickName = "Tester", X = 1312, Y = 896, Appearance = new PlayerAppearance(),
            Hp = 100, MaxHp = 100, Level = 3,
        });
        var delta = MemoryPackSerializer.Serialize(new PlayerDeltaData { CharacterId = 1, X = 1312, Y = 896, Facing = 64 });

        Assert.True(delta.Length < enter.Length / 2, $"delta={delta.Length}B enter={enter.Length}B");
        Assert.True(delta.Length <= 24, $"위치만 바뀐 delta가 {delta.Length}바이트다. 24바이트를 넘으면 표현을 다시 봐야 한다.");
    }
}
