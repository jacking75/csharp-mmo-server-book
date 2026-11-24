using GatewayServer.Field;
using GatewayServer.Networking;
using Microsoft.Extensions.Logging;
using SharedProtocol;
using SharedObservability;
using System.Threading;

namespace GatewayServer.Handlers;

/// <summary>
/// 캐릭터가 소유한 상태(HP·인벤토리·골드·퀘스트)를 건드리는 요청을 Field로 넘긴다.
///
/// 왜 Gateway가 직접 DBWorker를 부르지 않는가: 이 요청들은 모두 writer lease를 요구하고,
/// 그 lease를 쥔 곳은 Field다. Gateway는 OwnerId·OwnerEpoch를 알지 못한다.
/// 반대로 친구·길드·랭킹은 소유 상태를 건드리지 않으므로 Gateway가 DBWorker에 바로 묻는다.
/// </summary>
public sealed class FieldRequestHandler(
    FieldAdmissionProcessor admissions,
    FieldGameConnectionManager field,
    ILogger<FieldRequestHandler> logger)
{
    private readonly FieldAdmissionProcessor _admissions = admissions;
    private readonly FieldGameConnectionManager _field = field;

    public void RegisterTo(PacketDispatcher dispatcher)
    {
        dispatcher.Map(PacketId.AttackNpcRequest, Handle);
        dispatcher.Map(PacketId.SkillListRequest, Handle);
        dispatcher.Map(PacketId.UseSkillRequest, Handle);
        dispatcher.Map(PacketId.ReviveRequest, Handle);
        dispatcher.Map(PacketId.DiscardItemRequest, Handle);
        // 6단계 콘텐츠도 같은 이유로 Field를 지난다.
        dispatcher.Map(PacketId.ShopCommandRequest, Handle);
        dispatcher.Map(PacketId.MailListRequest, Handle);
        dispatcher.Map(PacketId.MailClaimRequest, Handle);
        dispatcher.Map(PacketId.QuestCommandRequest, Handle);
        dispatcher.Map(PacketId.TradeCommandRequest, Handle);
        // 채널 변경도 Field 를 지난다 — 지금 서 있는 좌표를 아는 것은 Field 뿐이다.
        dispatcher.Map(PacketId.ChannelChangeRequest, Handle);
    }

    private void Handle(NetworkPacket packet)
    {
        if (!_admissions.IsActive(packet.SessionId, out var admissionId))
        {
            return;
        }

        _field.ForwardPublicAsync(packet.SessionId, admissionId, packet.Data, CancellationToken.None)
            .Observe(logger, "field request forwarding");
    }
}
