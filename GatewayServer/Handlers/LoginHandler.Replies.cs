using Microsoft.Extensions.Logging;
using MemoryPack;

using GatewayServer.Networking;
using GatewayServer.Protocol;
using SharedProtocol;

namespace GatewayServer.Handlers;

// 프로토콜 버전 확인과 로그인·재개 응답 패킷.
public sealed partial class LoginHandler
{
    /// <summary>
    /// 헤더에 실린 프로토콜 버전을 본다. 다르면 강제 업데이트를 알리고 끊는다 —
    /// 배치가 다른 패킷을 계속 읽으면 쓰레기 값을 조용히 믿게 된다.
    /// </summary>
    private bool AcceptProtocolVersion(string sessionId, NetworkPacket packet)
    {
        if (PacketHeader.ReadVersion(packet.Data) == PacketHeader.ProtocolVersion)
        {
            return true;
        }

        _logger.LogWarning("Protocol version mismatch. Session={SessionId} Client={ClientVersion} Server={ServerVersion}",
            sessionId, PacketHeader.ReadVersion(packet.Data), PacketHeader.ProtocolVersion);
        Reply(sessionId, GatewayErrorCode.ProtocolVersionMismatch);
        Notify(sessionId, GatewayErrorCode.ProtocolVersionMismatch);
        _connections.Close(sessionId);
        return false;
    }

    // 로그인 응답은 전부 여기를 지난다. 인증 실패율은 이 한 곳에서만 세면 된다.
    private void Reply(string sessionId, GatewayErrorCode result)
    {
        _metrics.AuthCompleted(result);
        var response = new LoginResponse { Result = (short)result };
        var data = MemoryPackSerializer.Serialize(response);
        PacketHeader.Write(data, PacketId.LoginResponse);
        _connections.Send(sessionId, data);
    }

    private void ReplyResume(string sessionId, GatewayErrorCode result)
    {
        _metrics.AuthCompleted(result);
        var data = MemoryPackSerializer.Serialize(new ResumeResponse { Result = (short)result });
        PacketHeader.Write(data, PacketId.ResumeResponse);
        _connections.Send(sessionId, data);
    }

    private void Notify(string sessionId, GatewayErrorCode result)
    {
        var notification = new ForceCloseNotification { Result = (short)result };
        var data = MemoryPackSerializer.Serialize(notification);
        PacketHeader.Write(data, PacketId.ForceClose);
        _connections.Send(sessionId, data);
    }
}
