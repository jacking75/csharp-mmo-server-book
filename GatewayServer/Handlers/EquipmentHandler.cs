using GatewayServer.Field;
using GatewayServer.Networking;
using SharedProtocol;
using System.Threading;

namespace GatewayServer.Handlers;

public sealed class EquipmentHandler(FieldAdmissionProcessor admissions, FieldGameConnectionManager field)
{
    private readonly FieldAdmissionProcessor _admissions = admissions;
    private readonly FieldGameConnectionManager _field = field;

    public void RegisterTo(PacketDispatcher dispatcher)
    {
        dispatcher.Map(PacketId.EquipmentInventoryRequest, Handle);
        dispatcher.Map(PacketId.ChangeEquipmentRequest, Handle);
    }

    private void Handle(NetworkPacket packet)
    {
        if (!_admissions.IsActive(packet.SessionId, out var admissionId)) return;
        _ = _field.ForwardPublicAsync(packet.SessionId, admissionId, packet.Data, CancellationToken.None);
    }
}
