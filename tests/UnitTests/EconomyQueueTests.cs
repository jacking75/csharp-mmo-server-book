using FieldServer.World;
using MemoryPack;
using SharedProtocol;
using Xunit;

namespace UnitTests;

/// <summary>
/// 메모리에 먼저 반영한 변경은 캐릭터마다 한 줄로 서서 DB에 하나씩 간다. 앞 요청이 거절되면 메모리를 되돌리고 알린 뒤,
/// 다음 요청을 보내기 전에 DB를 다시 읽는다. 순서가 섞이면 DB가 처리한 순서와 메모리에 반영한 순서가 달라진다.
/// </summary>
public class EconomyQueueTests
{
    private static void Discard(FieldRuntimeFixture fixture, long itemId)
    {
        var packet = MemoryPackSerializer.Serialize(new DiscardItemRequest { CommandId = Guid.NewGuid().ToString("N"), CharacterItemId = itemId });
        PacketHeader.Write(packet, PacketId.DiscardItemRequest);
        fixture.World.TryGet(fixture.Admission.AdmissionId, out var player);
        fixture.Runtime.QueueClientPacket(fixture.Admission.GatewayInstanceId, fixture.Admission.SessionId, fixture.Admission.AdmissionId,
            player!.RouteEpoch, packet);
    }

    [Fact]
    public async Task 거절된_변경은_되돌려_알리고_다시_읽은_뒤에야_다음_요청이_나간다()
    {
        await using var fixture = new FieldRuntimeFixture();
        fixture.Handler.Equipment = new EquipmentStateData
        {
            CharacterId = 1,
            Items =
            [
                new EquipmentItemData { CharacterItemId = 10, Code = 3001, Quantity = 1, MaxStack = 1, Slot = EquipmentItemData.NoSlot },
                new EquipmentItemData { CharacterItemId = 11, Code = 3001, Quantity = 1, MaxStack = 1, Slot = EquipmentItemData.NoSlot },
            ],
        };
        fixture.Handler.DiscardResults.Enqueue((int)CharacterServiceResult.NotFound);
        await fixture.JoinAsync();
        Assert.True(fixture.World.TryGet(fixture.Admission.AdmissionId, out var player));

        Discard(fixture, 10);
        Discard(fixture, 11);
        fixture.Runtime.RunTick(fixture.Time.GetTimestamp());

        // DB 응답 전인데 둘 다 가방에서 빠져 보인다.
        Assert.Empty(player.Equipment.Items);

        for (var attempt = 0; player.HasPendingEconomy && attempt < 100; attempt++)
        {
            fixture.Runtime.RunTick(fixture.Time.GetTimestamp());
            await Task.Delay(1);
        }

        // 첫 버리기가 거절되었다. 두 번째는 그 결과와 다시 읽기를 기다렸다가 나갔다.
        Assert.Equal(["discard:10", "load", "discard:11"], fixture.Handler.EconomyCalls);
        Assert.Equal(10, Assert.Single(player.Equipment.Items).CharacterItemId);

        var taking = fixture.Runtime.TakeOutboundAsync(fixture.Admission.GatewayInstanceId, CancellationToken.None);
        await fixture.PumpAsync(taking);
        var rollback = (await taking).Packets.Select(packet => packet.Buffer.AsSpan(0, packet.Length).ToArray())
            .Where(packet => PacketHeader.ReadId(packet) == (ushort)PacketId.EconomyRollbackNotice)
            .Select(packet => MemoryPackSerializer.Deserialize<EconomyRollbackNotice>(packet)!)
            .Single();
        Assert.Equal((byte)EconomyRollbackKind.Discard, rollback.Kind);
        Assert.Equal((short)CharacterServiceResult.NotFound, rollback.Result);
    }
}
