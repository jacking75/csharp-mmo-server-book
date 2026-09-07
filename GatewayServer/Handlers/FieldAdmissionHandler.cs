using MemoryPack;
using System;
using GatewayServer.Networking;
using GatewayServer.Protocol;
using SharedProtocol;

namespace GatewayServer.Handlers;

public sealed class FieldAdmissionHandler(FieldAdmissionProcessor processor, ClientConnectionRegistry connections)
{
    public void RegisterTo(PacketDispatcher dispatcher) => dispatcher.Map(InternalPacketId.FieldAdmissionResult, HandleResult);

    private void HandleResult(NetworkPacket packet)
    {
        var result = (FieldAdmissionWorkResult)packet.Payload;
        if (!processor.IsCurrent(result.SessionId, result.AdmissionId) || !connections.IsConnected(result.SessionId)) return;
        var response = result.Response;
        var error = result.Unavailable ? GatewayErrorCode.FieldUnavailable
            : response.Result != (int)FieldAdmissionResult.None ? GatewayErrorCode.FieldEntryRejected
            : GatewayErrorCode.None;
        if (error == GatewayErrorCode.None
            && (response.CharacterId <= 0 || response.WorldId != processor.WorldId || response.ChannelId <= 0
                || response.MapId != 1 || !float.IsFinite(response.SpawnX) || !float.IsFinite(response.SpawnY)))
            error = GatewayErrorCode.FieldEntryRejected;

        var packetData = new FieldEnterResponse
        {
            Result = (short)error, CharacterId = response.CharacterId, WorldId = response.WorldId,
            ChannelId = response.ChannelId, MapId = response.MapId, SpawnX = response.SpawnX, SpawnY = response.SpawnY,
        };
        var data = MemoryPackSerializer.Serialize(packetData);
        PacketHeader.Write(data, PacketId.FieldEnterResponse);
        connections.Send(result.SessionId, data);
        if (error != GatewayErrorCode.None) connections.Close(result.SessionId);
        else processor.Activate(result.SessionId, result.AdmissionId);
    }
}
