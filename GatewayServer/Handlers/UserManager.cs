using System.Collections.Generic;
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

    public GatewayErrorCode Add(string sessionId, long accountId, long characterId, string nickName, int worldId, int channelId, int mapId, string accountOwnerToken)
    {
        lock (_gate)
        {
            if (_usersBySession.ContainsKey(sessionId)) return GatewayErrorCode.DuplicateSession;
            if (_sessionByAccount.ContainsKey(accountId)) return GatewayErrorCode.AccountAlreadyConnected;
            if (_usersBySession.Count >= _maxUsers) return GatewayErrorCode.ServerFull;
            _usersBySession.Add(sessionId, new ConnectedUser(accountId, characterId, nickName, worldId, channelId, mapId, accountOwnerToken));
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
                _sessionByAccount.Remove(user.AccountId);
        }
    }

    public ConnectedUser Find(string sessionId)
    {
        lock (_gate) return _usersBySession.GetValueOrDefault(sessionId);
    }
}

public sealed record ConnectedUser(long AccountId, long CharacterId, string NickName, int WorldId, int ChannelId, int MapId, string AccountOwnerToken);
