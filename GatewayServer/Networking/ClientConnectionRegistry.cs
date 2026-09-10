using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;

using Microsoft.Extensions.Logging;

namespace GatewayServer.Networking;

// 살아있는 클라이언트 세션을 세션 ID로 보관하고, 세션에 패킷을 보낸다.
// 접속/해제 콜백(IO 스레드)과 전송(처리 스레드)에서 함께 쓰므로 스레드 안전하게 둔다.
// 접속 시각을 함께 보관해 미인증 세션 정리(AuthTimeoutMonitor)에 쓴다.
// 접속 시각은 프레임워크 클럭에 의존하지 않도록 여기서 직접 기록한다.
public sealed class ClientConnectionRegistry
{
    private sealed record Entry(ClientSession Session, DateTime ConnectedAtUtc);

    private readonly ConcurrentDictionary<string, Entry> _sessions = new();
    private readonly ILogger<ClientConnectionRegistry> _logger;

    public ClientConnectionRegistry(ILogger<ClientConnectionRegistry> logger, GatewayMetrics metrics)
    {
        _logger = logger;
        metrics.ObserveSessions(() => _sessions.Count);
    }

    public void Register(ClientSession session)
        => _sessions[session.SessionID] = new Entry(session, DateTime.UtcNow);

    public void Unregister(string sessionId) => _sessions.TryRemove(sessionId, out _);

    public bool IsConnected(string sessionId) => _sessions.ContainsKey(sessionId);

    // 세션 ID와 접속 시각(UTC)의 현재 스냅샷. 열거 중 변경돼도 안전하다.
    public IReadOnlyList<(string SessionId, DateTime ConnectedAtUtc)> Snapshot()
        => _sessions.Select(kv => (kv.Key, kv.Value.ConnectedAtUtc)).ToList();

    public void Close(string sessionId)
    {
        if (_sessions.TryGetValue(sessionId, out var entry))
        {
            entry.Session.Close();
        }
    }

    public void Send(string sessionId, byte[] data)
    {
        if (!_sessions.TryGetValue(sessionId, out var entry))
        {
            return;
        }

        try
        {
            // 손교환이 끝난 연결로 나가는 것은 모두 봉인한다(P01). 보내는 쪽 코드는 이 한 줄 말고는
            // 암호화를 알지 못한다 — 처리기들이 만든 평문 프레임을 그대로 넘기면 된다.
            if (entry.Session.Cipher is { } cipher) data = cipher.Seal(data);
            entry.Session.Send(data, 0, data.Length);
        }
        catch (Exception ex)
        {
            // 전송 타임아웃 등이 발생할 수 있다.
            _logger.LogError(ex, "세션 {SessionId} 전송 실패", sessionId);
            entry.Session.SendEndWhenSendingTimeOut();
            entry.Session.Close();
        }
    }
}
