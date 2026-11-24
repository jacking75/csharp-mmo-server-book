using MemoryPack;
using GatewayServer.Networking;
using GatewayServer.Protocol;
using SharedProtocol;

namespace GatewayServer.Handlers;

public sealed class LeaveFieldHandler(FieldAdmissionProcessor admissions, ClientConnectionRegistry connections)
{
    public void RegisterTo(PacketDispatcher dispatcher)
    {
        dispatcher.Map(PacketId.LeaveFieldRequest, HandleRequest);
        dispatcher.Map(InternalPacketId.FieldLeaveResult, HandleResult);
    }

    private void HandleRequest(NetworkPacket packet)
    {
        if (!admissions.BeginLeave(packet.SessionId))
        {
            Send(packet.SessionId, GatewayErrorCode.FieldEntryRejected);
            return;
        }
    }

    private void HandleResult(NetworkPacket packet)
    {
        var result = (FieldAdmissionWorkResult)packet.Payload;
        if (!result.IsLeave)
        {
            return;
        }

        Send(result.SessionId, result.Unavailable ? GatewayErrorCode.FieldUnavailable : GatewayErrorCode.None);
        connections.Close(result.SessionId);
    }

    private void Send(string sessionId, GatewayErrorCode result)
    {
        var response = new LeaveFieldResponse { Result = (short)result };
        var data = MemoryPackSerializer.Serialize(response);
        PacketHeader.Write(data, PacketId.LeaveFieldResponse);
        connections.Send(sessionId, data);
    }
}
