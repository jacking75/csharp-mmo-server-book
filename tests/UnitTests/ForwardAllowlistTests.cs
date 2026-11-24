using GatewayServer.Field;
using SharedProtocol;
using Xunit;

namespace UnitTests;

public sealed class ForwardAllowlistTests
{
    [Fact]
    public void FieldToClientPacketBandMatchesForwardAllowlist()
    {
        ushort[] expected =
        [
            (ushort)PacketId.EntityEnter, (ushort)PacketId.EntityDelta, (ushort)PacketId.EntityLeave,
            (ushort)PacketId.MapChanged, (ushort)PacketId.EquipmentInventoryResponse, (ushort)PacketId.ChangeEquipmentResponse,
            (ushort)PacketId.AppearanceChanged, (ushort)PacketId.SkillListResponse, (ushort)PacketId.SkillUsed,
            (ushort)PacketId.PlayerDied, (ushort)PacketId.PlayerRevived, (ushort)PacketId.CharacterProgress,
            (ushort)PacketId.NpcKilled, (ushort)PacketId.DiscardItemResponse, (ushort)PacketId.EconomyRollbackNotice,
            (ushort)PacketId.ChannelChangeResponse,
            (ushort)PacketId.ShopCommandResponse,
            (ushort)PacketId.MailListResponse, (ushort)PacketId.MailClaimResponse, (ushort)PacketId.QuestListResponse,
            (ushort)PacketId.QuestCommandResponse, (ushort)PacketId.TradeStateNotice,
        ];

        Assert.Equal(expected.Order(), FieldGameConnectionManager.ForwardablePacketIds.Order());
    }
}
