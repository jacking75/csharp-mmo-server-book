using System;
using System.Collections.Concurrent;

using Microsoft.Extensions.Logging;
using MemoryPack;

using GatewayServer.Networking;
using GatewayServer.Protocol;
using GatewayServer.Redis;
using SharedObservability;
using SharedProtocol;

namespace GatewayServer.Handlers;

// 로그인 서버가 발급한 EnterFieldToken을 검증한다.
// 1단계(패킷 스레드): 요청을 받아 Redis 처리 스레드로 토큰 조회를 넘긴다.
// 2단계(패킷 스레드): Redis 스레드가 되돌려 준 결과로 검증하고 응답한다.
// 같은 세션의 요청/결과/해제는 세션 샤딩 덕에 항상 같은 샤드 스레드에서 직렬로 실행된다.
// 서로 다른 세션은 다른 샤드 스레드에서 동시에 처리되므로, 세션 횡단 상태만 스레드 안전하다.
public sealed class LoginHandler
{
    private readonly ClientConnectionRegistry _connections;
    private readonly UserManager _users;
    private readonly RedisProcessor _redis;
    private readonly RedisTokenStore _tokenStore;
    private readonly FieldAdmissionProcessor _fieldAdmission;
    private readonly GatewayMetrics _metrics;
    private readonly GameLogClient _gameLog;
    private readonly ILogger<LoginHandler> _logger;

    // 접속 시각. 종료 로그의 "얼마나 있었나"를 여기서 뺀다(O06). 세션마다 하나라 세션 종료 때 지운다.
    private readonly ConcurrentDictionary<string, long> _loginAtUnixMs = new();

    // 토큰 조회가 진행 중인 세션. 응답 전 재요청으로 Redis 큐가 불어나는 것을 막는다.
    // 서로 다른 세션이 다른 샤드 스레드에서 동시에 만지므로 ConcurrentDictionary를 쓴다.
    private readonly ConcurrentDictionary<string, byte> _pendingLogins = new();

    public LoginHandler(
        ClientConnectionRegistry connections,
        UserManager users,
        RedisProcessor redis,
        RedisTokenStore tokenStore,
        FieldAdmissionProcessor fieldAdmission,
        GatewayMetrics metrics,
        GameLogClient gameLog,
        ILogger<LoginHandler> logger)
    {
        _connections = connections;
        _users = users;
        _redis = redis;
        _tokenStore = tokenStore;
        _fieldAdmission = fieldAdmission;
        _metrics = metrics;
        _gameLog = gameLog;
        _logger = logger;
    }

    public void RegisterTo(PacketDispatcher dispatcher)
    {
        dispatcher.Map(PacketId.LoginRequest, HandleLoginRequest);
        dispatcher.Map(PacketId.ResumeRequest, HandleResumeRequest);
        dispatcher.Map(InternalPacketId.TokenLookupResult, HandleTokenLookupResult);
        dispatcher.Map(InternalPacketId.ClientDisconnected, HandleDisconnected);
    }

    private void HandleLoginRequest(NetworkPacket packet)
    {
        var sessionId = packet.SessionId;

        // 버전 협상은 로그인 한 번으로 끝낸다(S04). 이후 패킷은 같은 클라이언트가 보내므로 매번 볼 이유가 없다.
        if (!AcceptProtocolVersion(sessionId, packet)) return;

        // 이미 로그인했거나 조회가 진행 중이면 중복 요청이다.
        if (_users.Find(sessionId) != null || !_pendingLogins.TryAdd(sessionId, 0))
        {
            Reply(sessionId, GatewayErrorCode.AlreadyLoggedIn);
            return;
        }

        var request = MemoryPackSerializer.Deserialize<LoginRequest>(packet.Data);
        if (request is null || request.AccountId <= 0 || string.IsNullOrWhiteSpace(request.EnterFieldToken))
        {
            _pendingLogins.TryRemove(sessionId, out _);
            Reply(sessionId, GatewayErrorCode.InvalidEnterFieldToken);
            _connections.Close(sessionId);
            return;
        }

        // Redis 조회는 전용 스레드에 맡기고 여기서는 블로킹하지 않는다. 결과는 내부 패킷으로 돌아온다.
        if (!_redis.Enqueue(new TokenLookupRequest(sessionId, request.AccountId, request.EnterFieldToken)))
        {
            _pendingLogins.TryRemove(sessionId, out _);
            Reply(sessionId, GatewayErrorCode.TokenLookupFailed);
            _connections.Close(sessionId);
        }
    }

    private void HandleTokenLookupResult(NetworkPacket packet)
    {
        var result = (TokenLookupResult)packet.Payload;
        var sessionId = result.SessionId;

        _pendingLogins.TryRemove(sessionId, out _);

        // 조회하는 동안 접속이 끊겼으면 무시한다(사용자 등록 누수 방지).
        if (!_connections.IsConnected(sessionId))
        {
            if (result.Result.Accepted) _tokenStore.Release(result.AccountId, result.Result.OwnerToken);
            return;
        }

        // Redis 장애는 "토큰 없음"과 구분해 응답한다.
        if (result.Result.StoreError)
        {
            Reply(sessionId, GatewayErrorCode.TokenLookupFailed);
            return;
        }

        if (!result.Result.Accepted || result.Result.Ticket is null)
        {
            Reply(sessionId, GatewayErrorCode.InvalidEnterFieldToken);
            return;
        }

        if (result.Result.Ticket.AccountId != result.AccountId)
        {
            Reply(sessionId, GatewayErrorCode.InvalidEnterFieldToken);
            _tokenStore.Release(result.AccountId, result.Result.OwnerToken);
            _connections.Close(sessionId);
            return;
        }

        if (result.Result.Ticket.WorldId != _fieldAdmission.WorldId)
        {
            Reply(sessionId, GatewayErrorCode.WorldMismatch);
            _tokenStore.Release(result.AccountId, result.Result.OwnerToken);
            _connections.Close(sessionId);
            return;
        }
        if (result.Result.Ticket.ChannelId <= 0)
        {
            Reply(sessionId, GatewayErrorCode.InvalidEnterFieldToken);
            _tokenStore.Release(result.AccountId, result.Result.OwnerToken);
            _connections.Close(sessionId);
            return;
        }

        var addResult = _users.Add(sessionId, result.AccountId, result.Result.Ticket.CharacterId, result.Result.Ticket.NickName,
            result.Result.Ticket.WorldId, result.Result.Ticket.ChannelId, result.Result.Ticket.MapId, result.Result.OwnerToken);
        if (addResult != GatewayErrorCode.None)
        {
            Reply(sessionId, addResult);
            _tokenStore.Release(result.AccountId, result.Result.OwnerToken);

            if (addResult == GatewayErrorCode.ServerFull)
            {
                Notify(sessionId, GatewayErrorCode.ServerFull);
            }
            _connections.Close(sessionId);
            return;
        }

        Reply(sessionId, GatewayErrorCode.None);
        _fieldAdmission.Begin(sessionId, _users.Find(sessionId));
        _loginAtUnixMs[sessionId] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        _gameLog.Enqueue(GameEventType.Login, result.AccountId, result.Result.Ticket.CharacterId);
        _logger.LogDebug("로그인 성공 Account={AccountId} Nick={NickName}", result.AccountId, result.UserInfo.NickName);
    }

    /// <summary>
    /// 끊겼던 클라이언트가 재개 토큰을 들고 돌아왔다(N05).
    /// 계정 락과 Field 입장은 그동안 Gateway가 붙잡고 있었으므로 Redis 티켓을 다시 볼 필요가 없다.
    /// </summary>
    private void HandleResumeRequest(NetworkPacket packet)
    {
        var sessionId = packet.SessionId;
        if (!AcceptProtocolVersion(sessionId, packet)) return;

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

    /// <summary>
    /// 헤더에 실린 프로토콜 버전을 본다(S04). 다르면 강제 업데이트를 알리고 끊는다 —
    /// 배치가 다른 패킷을 계속 읽으면 쓰레기 값을 조용히 믿게 된다.
    /// </summary>
    private bool AcceptProtocolVersion(string sessionId, NetworkPacket packet)
    {
        if (PacketHeader.ReadVersion(packet.Data) == PacketHeader.ProtocolVersion) return true;
        _logger.LogWarning("프로토콜 버전 불일치 Session={SessionId} Client={ClientVersion} Server={ServerVersion}",
            sessionId, PacketHeader.ReadVersion(packet.Data), PacketHeader.ProtocolVersion);
        Reply(sessionId, GatewayErrorCode.ProtocolVersionMismatch);
        Notify(sessionId, GatewayErrorCode.ProtocolVersionMismatch);
        _connections.Close(sessionId);
        return false;
    }

    private void HandleDisconnected(NetworkPacket packet)
    {
        _pendingLogins.TryRemove(packet.SessionId, out _);
        if (_users.Find(packet.SessionId) is { } user && _loginAtUnixMs.TryRemove(packet.SessionId, out var loginAt))
        {
            var seconds = (DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - loginAt) / 1000;
            _gameLog.Enqueue(GameEventType.Logout, user.AccountId, user.CharacterId, seconds);
        }
        _fieldAdmission.Disconnected(packet.SessionId);
        _users.Remove(packet.SessionId);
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
