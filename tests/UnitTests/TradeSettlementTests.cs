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

    private static Task SendAsync(FieldRuntimeFixture fixture, FieldJoinRequest from, TradeCommand command, string target = "")
    {
        var packet = MemoryPackSerializer.Serialize(new TradeCommandRequest { Command = (byte)command, Target = target });
        PacketHeader.Write(packet, PacketId.TradeCommandRequest);
        fixture.World.TryGet(from.AdmissionId, out var player);
        return fixture.Runtime.QueueClientPacketAsync(from.GatewayInstanceId, from.SessionId, from.AdmissionId, player!.RouteEpoch, packet, CancellationToken.None);
    }

    [Fact]
    public async Task 정산이_진행_중일_때_확정을_다시_보내도_한_번만_정산한다()
    {
        await using var fixture = new FieldRuntimeFixture();
        var partner = PartnerAdmission();
        await fixture.JoinAsync();
        await fixture.JoinAsync(partner);
        await fixture.PumpAsync(SendAsync(fixture, fixture.Admission, TradeCommand.Request, partner.NickName));
        await fixture.PumpAsync(SendAsync(fixture, partner, TradeCommand.Accept));
        await fixture.PumpAsync(SendAsync(fixture, fixture.Admission, TradeCommand.Offer));
        await fixture.PumpAsync(SendAsync(fixture, fixture.Admission, TradeCommand.Confirm));

        fixture.Handler.HoldTradeSettle = true;
        var settling = SendAsync(fixture, partner, TradeCommand.Confirm);
        while (!fixture.Handler.TradeSettleStarted.Task.IsCompleted)
        {
            fixture.Runtime.RunTick(fixture.Time.GetTimestamp());
            await Task.Delay(1);
        }

        // 정산 응답을 기다리는 동안 양쪽이 확정을 다시 보낸다(재전송·연타). 정산이 붙잡혀 있어도 두 번째 정산이 나갔는지는 바로 드러난다.
        var resent = new[] { SendAsync(fixture, fixture.Admission, TradeCommand.Confirm), SendAsync(fixture, partner, TradeCommand.Confirm) };
        for (var tick = 0; tick < 20; tick++)
        {
            fixture.Runtime.RunTick(fixture.Time.GetTimestamp());
            await Task.Delay(1);
        }
        var settleCountWhileSettling = fixture.Handler.TradeSettleCount;

        fixture.Handler.AllowTradeSettle.SetResult(true);
        await fixture.PumpAsync(Task.WhenAll(resent.Append(settling)).WaitAsync(TimeSpan.FromSeconds(5)));

        Assert.Equal(1, settleCountWhileSettling);
        Assert.Equal(1, fixture.Handler.TradeSettleCount);
    }
}
