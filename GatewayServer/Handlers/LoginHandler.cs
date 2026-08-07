using System.Collections.Concurrent;

using Microsoft.Extensions.Logging;
using MemoryPack;

using GatewayServer.Networking;
using GatewayServer.Protocol;
using GatewayServer.Redis;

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
    private readonly ILogger<LoginHandler> _logger;

    // 토큰 조회가 진행 중인 세션. 응답 전 재요청으로 Redis 큐가 불어나는 것을 막는다.
    // 서로 다른 세션이 다른 샤드 스레드에서 동시에 만지므로 ConcurrentDictionary를 쓴다.
    private readonly ConcurrentDictionary<string, byte> _pendingLogins = new();

    public LoginHandler(
        ClientConnectionRegistry connections,
        UserManager users,
        RedisProcessor redis,
        ILogger<LoginHandler> logger)
    {
        _connections = connections;
        _users = users;
        _redis = redis;
        _logger = logger;
    }

    public void RegisterTo(PacketDispatcher dispatcher)
    {
        dispatcher.Map(PacketId.LoginRequest, HandleLoginRequest);
        dispatcher.Map(PacketId.TokenLookupResult, HandleTokenLookupResult);
        dispatcher.Map(PacketId.ClientDisconnected, HandleDisconnected);
    }

    private void HandleLoginRequest(NetworkPacket packet)
    {
        var sessionId = packet.SessionId;

        // 이미 로그인했거나 조회가 진행 중이면 중복 요청이다.
        if (_users.Find(sessionId) != null || !_pendingLogins.TryAdd(sessionId, 0))
        {
            Reply(sessionId, ErrorCode.AlreadyLoggedIn);
            return;
        }

        var request = MemoryPackSerializer.Deserialize<LoginRequest>(packet.Data);

        // Redis 조회는 전용 스레드에 맡기고 여기서는 블로킹하지 않는다. 결과는 내부 패킷으로 돌아온다.
        _redis.Enqueue(new TokenLookupRequest(sessionId, request.AccountId, request.EnterFieldToken));
    }

    private void HandleTokenLookupResult(NetworkPacket packet)
    {
        var result = (TokenLookupResult)packet.Payload;
        var sessionId = result.SessionId;

        _pendingLogins.TryRemove(sessionId, out _);

        // 조회하는 동안 접속이 끊겼으면 무시한다(사용자 등록 누수 방지).
        if (!_connections.IsConnected(sessionId))
        {
            return;
        }

        // Redis 장애는 "토큰 없음"과 구분해 응답한다.
        if (result.StoreError)
        {
            Reply(sessionId, ErrorCode.TokenLookupFailed);
            return;
        }

        if (result.UserInfo == null || result.UserInfo.AuthTokenForField != result.EnterFieldToken)
        {
            Reply(sessionId, ErrorCode.InvalidEnterFieldToken);
            return;
        }

        var addResult = _users.Add(sessionId, result.AccountId, result.UserInfo.NickName);
        if (addResult != ErrorCode.None)
        {
            Reply(sessionId, addResult);

            if (addResult == ErrorCode.ServerFull)
            {
                Notify(sessionId, ErrorCode.ServerFull);
            }
            return;
        }

        Reply(sessionId, ErrorCode.None);
        _logger.LogDebug("로그인 성공 Account={AccountId} Nick={NickName}", result.AccountId, result.UserInfo.NickName);
    }

    private void HandleDisconnected(NetworkPacket packet)
    {
        _pendingLogins.TryRemove(packet.SessionId, out _);
        _users.Remove(packet.SessionId);
    }

    private void Reply(string sessionId, ErrorCode result)
    {
        var response = new LoginResponse { Result = (short)result };
        var data = MemoryPackSerializer.Serialize(response);
        PacketHeader.Write(data, PacketId.LoginResponse);
        _connections.Send(sessionId, data);
    }

    private void Notify(string sessionId, ErrorCode result)
    {
        var notification = new ForceCloseNotification { Result = (short)result };
        var data = MemoryPackSerializer.Serialize(notification);
        PacketHeader.Write(data, PacketId.ForceClose);
        _connections.Send(sessionId, data);
    }
}
