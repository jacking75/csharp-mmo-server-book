using System.Collections.Concurrent;
using System.Threading;

using Microsoft.Extensions.Options;

using GatewayServer.Protocol;

namespace GatewayServer.Handlers;

// 게이트웨이에 로그인(EnterFieldToken 검증 성공)한 사용자를 세션 ID로 관리한다.
// 여러 패킷 샤드 스레드가 동시에 호출하지만, 같은 세션의 Add/Remove/Find는
// 항상 같은 샤드 스레드에서만 일어난다. 정원 검사만 Interlocked로 전역 관리한다.
public sealed class UserManager
{
    private readonly int _maxUsers;
    private readonly ConcurrentDictionary<string, ConnectedUser> _users = new();
    private int _count;

    public UserManager(IOptions<GatewayOptions> options)
    {
        _maxUsers = options.Value.MaxConnectionNumber;
    }

    public ErrorCode Add(string sessionId, long accountId, string nickName)
    {
        // 정원을 먼저 선점하고, 실패 시 되돌린다. 초과 입장이 발생하지 않는다.
        if (Interlocked.Increment(ref _count) > _maxUsers)
        {
            Interlocked.Decrement(ref _count);
            return ErrorCode.ServerFull;
        }

        if (!_users.TryAdd(sessionId, new ConnectedUser(accountId, nickName)))
        {
            Interlocked.Decrement(ref _count);
            return ErrorCode.DuplicateSession;
        }

        return ErrorCode.None;
    }

    public void Remove(string sessionId)
    {
        if (_users.TryRemove(sessionId, out _))
        {
            Interlocked.Decrement(ref _count);
        }
    }

    public ConnectedUser Find(string sessionId)
        => _users.TryGetValue(sessionId, out var user) ? user : null;
}

public sealed record ConnectedUser(long AccountId, string NickName);
