using System;
using System.Net;
using System.Threading.Tasks;
using LoginServer.Application.Ports;
using LoginServer.Domain;
using Microsoft.Extensions.Logging;

namespace LoginServer.Application.Services;

public class EnterFieldService
{
    private readonly ICharacterInfoClient _characters;
    private readonly IRedisStore _redis;
    private readonly IMasterDataProvider _master;
    private readonly ServiceGate _gate;
    private readonly ILogger<EnterFieldService> _logger;

    public EnterFieldService(ICharacterInfoClient characters, IRedisStore redis, IMasterDataProvider master,
        ServiceGate gate, ILogger<EnterFieldService> logger)
    {
        _characters = characters;
        _redis = redis;
        _master = master;
        _gate = gate;
        _logger = logger;
    }

    public async Task<EnterFieldResult> EnterAsync(Int64 accountId, Int32 worldId, String nickName, UserInfo userInfo)
    {
        // 로그인만 막으면 점검 직전에 로그인해 둔 클라이언트가 그대로 들어온다(O05).
        var gate = await _gate.CheckAsync(accountId);
        if (gate != ErrorCode.None) return new EnterFieldResult { Result = gate };

        if (!_master.TryGetWorldInfo(worldId, out var worldInfo))
        {
            return new EnterFieldResult { Result = ErrorCode.InvalidWorld };
        }

        if (!IPAddress.TryParse(worldInfo.GateWayIp, out _)
            || !Int32.TryParse(worldInfo.GateWayPort, out var gatewayPort)
            || gatewayPort is < 1 or > 65535)
        {
            _logger.LogError("[EnterField] ErrorCode: {ErrorCode}", ErrorCode.InvalidWorld);
            return new EnterFieldResult { Result = ErrorCode.InvalidWorld };
        }

        var entry = await _characters.EntryAsync(worldId, accountId, nickName);
        var errorCode = CharacterServiceErrorMapper.ToLoginError(entry.Result, entry.CharacterErrorCode);
        if (errorCode != ErrorCode.None)
        {
            return new EnterFieldResult { Result = errorCode };
        }

        var charInfo = entry.Data;
        if (charInfo.AccountId != accountId)
        {
            _logger.LogError("[EnterField] ErrorCode: {ErrorCode}", ErrorCode.InvalidCharacterInfo);
            return new EnterFieldResult { Result = ErrorCode.InvalidCharacterInfo };
        }

        userInfo.CharacterId = charInfo.CharacterId;
        userInfo.NickName = nickName;
        userInfo.WorldId = (Int16)worldId;
        userInfo.FieldChannelNum = charInfo.ChannelNum;
        userInfo.MapId = charInfo.MapId;
        var ticket = Security.CreateAuthToken();
        errorCode = await _redis.IssueFieldTicketAsync(userInfo, ticket);
        if (errorCode != ErrorCode.None)
        {
            return new EnterFieldResult { Result = errorCode };
        }

        return new EnterFieldResult
        {
            Result = ErrorCode.None,
            EnterFieldToken = ticket,
            WorldAddressIp = worldInfo.GateWayIp,
            WorldAddressPort = worldInfo.GateWayPort
        };
    }
}
