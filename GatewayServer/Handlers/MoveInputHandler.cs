using MemoryPack;
using System.Threading;
using GatewayServer.Field;
using GatewayServer.Networking;
using Microsoft.Extensions.Logging;
using SharedProtocol;
using SharedObservability;

namespace GatewayServer.Handlers;

public sealed class MoveInputHandler(
    UserManager users,
    FieldAdmissionProcessor admissions,
    FieldGameConnectionManager field,
    ILogger<MoveInputHandler> logger)
{
    private readonly UserManager _users = users;
    private readonly FieldAdmissionProcessor _admissions = admissions;
    private readonly FieldGameConnectionManager _field = field;

    public void RegisterTo(PacketDispatcher dispatcher) => dispatcher.Map(PacketId.MoveInput, Handle);

    private void Handle(NetworkPacket packet)
    {
        var user = _users.Find(packet.SessionId);
        if (user is null || !_admissions.IsActive(packet.SessionId, out var admissionId))
        {
            return;
        }

        var input = MemoryPackSerializer.Deserialize<MoveInput>(packet.Data);
        if (input is null || input.DirectionX is < -1 or > 1 || input.DirectionY is < -1 or > 1)
        {
            return;
        }

        _field.ForwardMoveAsync(packet.SessionId, admissionId, input, CancellationToken.None)
            .Observe(logger, "move input forwarding");
    }
}
