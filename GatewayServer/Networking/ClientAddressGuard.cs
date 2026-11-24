using System;
using System.Collections.Concurrent;
using System.Linq;

using Microsoft.Extensions.Options;

namespace GatewayServer.Networking;

/// <summary>
/// 접속한 주소(IP) 단위의 두 가지 제한. 세션 단위 토큰 버킷(<see cref="SessionRateLimiter"/>)은 로그인 뒤의 패킷만 보므로
/// 로그인 전에 일어나는 두 가지는 여기서 막는다.
///
/// 1. <b>동시 연결 수.</b> 총 연결 상한(MaxConnectionNumber)만 있으면 한 주소가 슬롯을 전부 채워 정상 사용자가 들어오지 못한다.
/// 2. <b>손교환 횟수.</b> 손교환 한 번이 키쌍 생성과 RSA 서명을 시키므로(약 13ms) 로그인 전에도 CPU를 쓸 수 있다.
///
/// 한도는 이 프로세스 안의 값이다. Gateway가 여러 대면 한 주소의 실효 한도는 대수만큼 늘고, 프록시·NAT 뒤의
/// 클라이언트는 한 주소로 보이므로 공용 망(PC방 등)에서는 한도를 넉넉히 잡아야 한다. 정확한 제한은 앞단 장비의 몫이다.
/// </summary>
public sealed class ClientAddressGuard
{
    private static readonly TimeSpan HandshakeWindow = TimeSpan.FromMinutes(1);
    private const int PruneThreshold = 10_000;

    private readonly ConcurrentDictionary<string, int> _connections = new();
    private readonly ConcurrentDictionary<string, HandshakeCount> _handshakes = new();
    private readonly int _maxConnectionsPerAddress;
    private readonly int _maxHandshakesPerMinute;
    private readonly TimeProvider _time;

    public ClientAddressGuard(IOptions<GatewayOptions> options, TimeProvider time)
    {
        _maxConnectionsPerAddress = options.Value.MaxConnectionsPerAddress;
        _maxHandshakesPerMinute = options.Value.MaxHandshakesPerAddressPerMinute;
        _time = time;
    }

    /// <summary>새 연결을 받아도 되는가. true면 연결을 센 것이므로 연결이 끝날 때 <see cref="Release"/>를 불러야 한다.</summary>
    public bool TryAcquire(string address)
    {
        var count = _connections.AddOrUpdate(address, 1, (_, current) => current + 1);
        if (count <= _maxConnectionsPerAddress)
        {
            return true;
        }

        Release(address);
        return false;
    }

    public void Release(string address)
    {
        // 0이 되면 항목을 지운다. 지우지 않으면 접속했던 모든 주소가 영원히 사전에 남는다.
        var remaining = _connections.AddOrUpdate(address, 0, (_, current) => current - 1);
        if (remaining <= 0)
        {
            _connections.TryRemove(new(address, remaining));
        }
    }

    /// <summary>손교환 요청 하나를 받아 줘도 되는가. 1분 고정 창 안의 횟수로 센다.</summary>
    public bool AllowHandshake(string address)
    {
        var now = _time.GetUtcNow();
        if (_handshakes.Count > PruneThreshold)
        {
            Prune(now);
        }

        var entry = _handshakes.AddOrUpdate(address, _ => new HandshakeCount(now, 1),
            (_, current) => now - current.WindowStart >= HandshakeWindow
                ? new HandshakeCount(now, 1)
                : current with { Count = current.Count + 1 });
        return entry.Count <= _maxHandshakesPerMinute;
    }

    private void Prune(DateTimeOffset now)
    {
        foreach (var (address, entry) in _handshakes.ToArray())
        {
            if (now - entry.WindowStart >= HandshakeWindow)
            {
                _handshakes.TryRemove(new(address, entry));
            }
        }
    }

    private sealed record HandshakeCount(DateTimeOffset WindowStart, int Count);
}
