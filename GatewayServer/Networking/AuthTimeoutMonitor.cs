using System;
using System.Threading;

using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

using GatewayServer.Handlers;

namespace GatewayServer.Networking;

// 접속 후 제한 시간 안에 로그인하지 못한 세션을 주기적으로 끊는다.
// 좌석(MaxConnectionNumber)을 점유한 채 인증하지 않는 소켓으로부터 서버를 보호한다.
public sealed class AuthTimeoutMonitor
{
    private static readonly TimeSpan ScanInterval = TimeSpan.FromSeconds(5);

    private readonly ClientConnectionRegistry _connections;
    private readonly UserManager _users;
    private readonly TimeSpan _timeout;
    private readonly ILogger<AuthTimeoutMonitor> _logger;

    private Timer _timer;

    public AuthTimeoutMonitor(
        ClientConnectionRegistry connections,
        UserManager users,
        IOptions<GatewayOptions> options,
        ILogger<AuthTimeoutMonitor> logger)
    {
        _connections = connections;
        _users = users;
        _logger = logger;

        var seconds = options.Value.AuthTimeoutSeconds;
        if (seconds <= 0)
        {
            seconds = 10;
        }
        _timeout = TimeSpan.FromSeconds(seconds);
    }

    public void Start() => _timer = new Timer(_ => Sweep(), null, ScanInterval, ScanInterval);

    public void Stop() => _timer?.Dispose();

    private void Sweep()
    {
        try
        {
            // 접속 시각은 레지스트리가 UTC로 기록하므로 UTC로 비교한다.
            var deadline = DateTime.UtcNow - _timeout;

            foreach (var (sessionId, connectedAtUtc) in _connections.Snapshot())
            {
                if (connectedAtUtc < deadline && _users.Find(sessionId) == null)
                {
                    _logger.LogInformation("Unauthenticated session {SessionId} closed on timeout", sessionId);
                    _connections.Close(sessionId);
                }
            }
        }
        catch (Exception ex)
        {
            // Timer 콜백의 미처리 예외는 프로세스를 죽인다. 반드시 여기서 삼킨다.
            _logger.LogError(ex, "Unauthenticated session cleanup failed");
        }
    }
}
