using GatewayServer;
using GatewayServer.Field;
using Xunit;

namespace UnitTests;

/// <summary>
/// 같은 맵을 여러 Field 가 나눠 맡는다(X01). 표의 열쇠가 맵 하나에서 (맵, 채널)로 바뀌었고,
/// 그 목록은 설정이 아니라 등록소가 준다(X02).
/// </summary>
public class FieldRouteTableTests
{
    private static FieldRouteOptions Route(int mapId, int channelId, int port = 0) => new()
    {
        MapId = mapId,
        ChannelId = channelId,
        FieldInstanceName = $"field-map-{mapId}-ch{channelId}",
        HttpBaseUrl = $"http://127.0.0.1:{25200 + (port == 0 ? mapId * 10 + channelId : port)}/",
        TcpHost = "127.0.0.1",
        TcpPort = 25300 + mapId * 10 + channelId,
    };

    [Fact]
    public void 같은_맵의_여러_채널을_모두_받는다()
    {
        var table = new FieldRouteTable();

        Assert.True(table.Update([Route(1, 1), Route(1, 2), Route(2, 1)]));

        Assert.Equal(3, table.Routes.Count);
        Assert.True(table.TryGet(1, 1, out _));
        Assert.True(table.TryGet(1, 2, out _));
        Assert.Equal([1, 2], table.ChannelsOf(1));
        Assert.Equal([1], table.ChannelsOf(2));
    }

    [Fact]
    public void 같은_맵과_채널을_둘이_주장하면_둘_다_버린다()
    {
        var table = new FieldRouteTable();

        table.Update([Route(1, 1), Route(1, 1, port: 99), Route(2, 1)]);

        // 어느 쪽이 맞는지 알 방법이 없다. 아무 쪽이나 고르면 그 채널의 플레이어가 두 월드로 갈라진다.
        Assert.False(table.TryGet(1, 1, out _));
        Assert.True(table.TryGet(2, 1, out _));
    }

    [Fact]
    public void 없는_채널은_찾히지_않는다()
    {
        var table = new FieldRouteTable();
        table.Update([Route(1, 1)]);

        Assert.False(table.TryGet(1, 2, out _));
        Assert.Empty(table.ChannelsOf(9));
    }

    [Fact]
    public void 같은_목록을_다시_넣으면_바뀐_것이_없다고_답한다()
    {
        var table = new FieldRouteTable();
        table.Update([Route(1, 1), Route(1, 2)]);

        // 이 판정으로 링크 감시 루프가 "다시 붙을 필요가 없다"를 안다. 매번 바뀌었다고 하면 링크가 계속 끊긴다.
        Assert.False(table.Update([Route(1, 1), Route(1, 2)]));
        Assert.True(table.Update([Route(1, 1)]));
    }

    [Fact]
    public void 주소가_바뀌면_바뀐_것으로_본다()
    {
        var table = new FieldRouteTable();
        table.Update([Route(1, 1)]);

        // 같은 자리에 다른 프로세스가 올라온 것이므로 링크를 끊고 다시 맺어야 한다.
        Assert.True(table.Update([Route(1, 1, port: 77)]));
    }
}
