using GatewayServer.Field;
using GatewayServer.Networking;
using SharedProtocol;
using System.Threading;

namespace GatewayServer.Handlers;

public sealed class CombatHandler(FieldAdmissionProcessor admissions, FieldGameConnectionManager field)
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
    }

    private void Handle(NetworkPacket packet)
    {
        if (!_admissions.IsActive(packet.SessionId, out var admissionId)) return;
        _ = _field.ForwardPublicAsync(packet.SessionId, admissionId, packet.Data, CancellationToken.None);
    }
}
