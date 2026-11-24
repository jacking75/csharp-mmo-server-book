using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Extensions.Options;
using GatewayServer.Protocol;

namespace GatewayServer.Handlers;

public sealed class UserManager
{
    private readonly int _maxUsers;
    private readonly object _gate = new();
    private readonly Dictionary<string, ConnectedUser> _usersBySession = new();
    private readonly Dictionary<long, string> _sessionByAccount = new();

    public UserManager(IOptions<GatewayOptions> options) => _maxUsers = options.Value.MaxConnectionNumber;

    public GatewayErrorCode Add(string sessionId, long accountId, long characterId, string nickName,
        int worldId, int channelId, int mapId, string accountOwnerToken)
    {
        lock (_gate)
        {
            if (_usersBySession.ContainsKey(sessionId))
            {
                return GatewayErrorCode.DuplicateSession;
            }

            if (_sessionByAccount.ContainsKey(accountId))
            {
                return GatewayErrorCode.AccountAlreadyConnected;
            }

            if (_usersBySession.Count >= _maxUsers)
            {
                return GatewayErrorCode.ServerFull;
            }

            var user = new ConnectedUser(accountId, characterId, nickName, worldId, channelId, mapId, accountOwnerToken);
            _usersBySession.Add(sessionId, user);
            _sessionByAccount.Add(accountId, sessionId);
            return GatewayErrorCode.None;
        }
    }

    public void Remove(string sessionId)
    {
        lock (_gate)
        {
            if (_usersBySession.Remove(sessionId, out var user)
                && _sessionByAccount.TryGetValue(user.AccountId, out var ownerSession)
                && ownerSession == sessionId)
            {
                _sessionByAccount.Remove(user.AccountId);
            }
        }
    }

    public ConnectedUser Find(string sessionId)
    {
        lock (_gate)
        {
            return _usersBySession.GetValueOrDefault(sessionId);
        }
    }

    /// <summary>
    /// 이 Gateway에 붙어 있는 세션 중 그 캐릭터의 것을 찾는다. 없으면 null이다.
    /// 계정과 달리 색인을 따로 두지 않고 훑는 이유는, 이 조회가 귓속말·파티 명령처럼 드문 경로에서만
    /// 쓰이고 세션 수가 한 프로세스당 수천 규모이기 때문이다. 이동·전투 경로에는 쓰지 않는다.
    /// </summary>
    public string FindSessionByCharacter(long characterId)
    {
        lock (_gate)
        {
            return _usersBySession.FirstOrDefault(entry => entry.Value.CharacterId == characterId).Key;
        }
    }
}

public sealed record ConnectedUser(
    long AccountId,
    long CharacterId,
    string NickName,
    int WorldId,
    int ChannelId,
    int MapId,
    string AccountOwnerToken);
