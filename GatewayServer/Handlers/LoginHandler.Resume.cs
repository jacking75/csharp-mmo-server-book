using MemoryPack;

using GatewayServer.Networking;
using GatewayServer.Protocol;
using SharedProtocol;

namespace GatewayServer.Handlers;

// 재개: 끊겼던 클라이언트가 재개 토큰을 들고 돌아오는 경로.
public sealed partial class LoginHandler
{
    /// <summary>
    /// 끊겼던 클라이언트가 재개 토큰을 들고 돌아왔다.
    /// 계정 락과 Field 입장은 그동안 Gateway가 붙잡고 있었으므로 Redis 티켓을 다시 볼 필요가 없다.
    /// </summary>
    private void HandleResumeRequest(NetworkPacket packet)
    {
        var sessionId = packet.SessionId;
        if (!AcceptProtocolVersion(sessionId, packet))
        {
            return;
        }

        // 종료 중인 Gateway 에는 재개도 받지 않는다. 이어받은 입장을 DrainAsync 가 이미 정리한 뒤일 수 있다.
        if (_drain.IsDraining)
        {
            ReplyResume(sessionId, GatewayErrorCode.ServerShuttingDown);
            _connections.Close(sessionId);
            return;
        }

        if (_users.Find(sessionId) != null || _pendingLogins.ContainsKey(sessionId))
        {
            ReplyResume(sessionId, GatewayErrorCode.AlreadyLoggedIn);
            return;
        }

        var request = MemoryPackSerializer.Deserialize<ResumeRequest>(packet.Data);
        if (request is null || request.AccountId <= 0 || string.IsNullOrWhiteSpace(request.ResumeToken)
            || !_fieldAdmission.TryBeginResume(sessionId, request.AccountId, request.ResumeToken, out var user))
        {
            ReplyResume(sessionId, GatewayErrorCode.ResumeRejected);
            _connections.Close(sessionId);
            return;
        }

        // 세션 ID가 바뀌었으므로 UserManager에도 새로 등록한다. 실패하면 재결합을 진행할 수 없다.
        var addResult = _users.Add(sessionId, user.AccountId, user.CharacterId, user.NickName,
            user.WorldId, user.ChannelId, user.MapId, user.AccountOwnerToken);
        if (addResult != GatewayErrorCode.None)
        {
            ReplyResume(sessionId, addResult);
            _connections.Close(sessionId);
            return;
        }

        ReplyResume(sessionId, GatewayErrorCode.None);
    }
}
