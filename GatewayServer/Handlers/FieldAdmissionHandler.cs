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
        if (!processor.IsCurrent(result.SessionId, result.AdmissionId) || !connections.IsConnected(result.SessionId))
        {
            return;
        }

        var response = result.Response;
        var error = result.Unavailable ? GatewayErrorCode.FieldUnavailable
            : response.Result != (int)FieldAdmissionResult.None ? GatewayErrorCode.FieldEntryRejected
            : GatewayErrorCode.None;
        if (error == GatewayErrorCode.None
            && (response.CharacterId <= 0 || response.WorldId != processor.WorldId || response.ChannelId <= 0
                || response.MapId <= 0 || !float.IsFinite(response.SpawnX) || !float.IsFinite(response.SpawnY)))
        {
            error = GatewayErrorCode.FieldEntryRejected;
        }

        var packetData = new FieldEnterResponse
        {
            Result = (short)error, CharacterId = response.CharacterId, WorldId = response.WorldId,
            ChannelId = response.ChannelId, MapId = response.MapId, SpawnX = response.SpawnX, SpawnY = response.SpawnY,
            // 맵 자료 버전은 입장 때 한 번만 준다. 예전에는 스냅샷마다 실려 왔다.
            MapDataVersion = SharedWorld.MapCatalog.MapDataVersion,
            // 끊겼을 때 이 토큰으로 돌아온다. 실패한 입장에는 돌아갈 자리가 없으므로 주지 않는다.
            ResumeToken = error == GatewayErrorCode.None ? result.ResumeToken : string.Empty,
        };
        var data = MemoryPackSerializer.Serialize(packetData);
        PacketHeader.Write(data, PacketId.FieldEnterResponse);
        connections.Send(result.SessionId, data);

        if (error != GatewayErrorCode.None)
        {
            connections.Close(result.SessionId);
        }
        else
        {
            processor.Activate(result.SessionId, result.AdmissionId);
        }
    }
}
