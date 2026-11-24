using FieldServer.World;
using MemoryPack;
using SharedProtocol;
using Xunit;

namespace UnitTests;

/// <summary>거래 정산은 돈과 아이템을 옮기므로 같은 거래가 두 번 정산되면 안 된다.</summary>
public class TradeSettlementTests
{
    private static FieldJoinRequest PartnerAdmission() => new()
    {
        GatewayInstanceId = "gateway", AdmissionId = "admission-partner", SessionId = "session-partner",
        AccountId = 2, CharacterId = 2, NickName = "Partner", WorldId = 1, ChannelId = 1, MapId = 1,
    };

    private static void Send(FieldRuntimeFixture fixture, FieldJoinRequest from, TradeCommand command, string target = "")
    {
        var packet = MemoryPackSerializer.Serialize(new TradeCommandRequest { Command = (byte)command, Target = target });
        PacketHeader.Write(packet, PacketId.TradeCommandRequest);

        fixture.World.TryGet(from.AdmissionId, out var player);
        fixture.Runtime.QueueClientPacket(from.GatewayInstanceId, from.SessionId, from.AdmissionId, player!.RouteEpoch, packet);
    }

    private static async Task PumpTicksAsync(FieldRuntimeFixture fixture, int ticks)
    {
        for (var tick = 0; tick < ticks; tick++)
        {
            fixture.Runtime.RunTick(fixture.Time.GetTimestamp());
            await Task.Delay(1);
        }
    }

    [Fact]
    public async Task 정산이_진행_중일_때_확정을_다시_보내도_한_번만_정산한다()
    {
        await using var fixture = new FieldRuntimeFixture();
        var partner = PartnerAdmission();
        await fixture.JoinAsync();
        await fixture.JoinAsync(partner);

        Send(fixture, fixture.Admission, TradeCommand.Request, partner.NickName);
        Send(fixture, partner, TradeCommand.Accept);
        Send(fixture, fixture.Admission, TradeCommand.Offer);
        Send(fixture, fixture.Admission, TradeCommand.Confirm);

        fixture.Handler.HoldTradeSettle = true;
        Send(fixture, partner, TradeCommand.Confirm);
        for (var attempt = 0; !fixture.Handler.TradeSettleStarted.Task.IsCompleted && attempt < 100; attempt++)
        {
            await PumpTicksAsync(fixture, 1);
        }

        Assert.True(fixture.Handler.TradeSettleStarted.Task.IsCompleted);

        // 정산 응답을 기다리는 동안 양쪽이 확정을 다시 보낸다(재전송·연타). 정산이 붙잡혀 있어도 두 번째 정산이 나갔는지는 바로 드러난다.
        Send(fixture, fixture.Admission, TradeCommand.Confirm);
        Send(fixture, partner, TradeCommand.Confirm);
        await PumpTicksAsync(fixture, 20);
        var settleCountWhileSettling = fixture.Handler.TradeSettleCount;

        fixture.Handler.AllowTradeSettle.SetResult(true);
        await PumpTicksAsync(fixture, 20);

        Assert.Equal(1, settleCountWhileSettling);
        Assert.Equal(1, fixture.Handler.TradeSettleCount);
    }
}
