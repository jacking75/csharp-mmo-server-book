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
    private readonly ILogger<EnterFieldService> _logger;

    public EnterFieldService(ICharacterInfoClient characters, IRedisStore redis, IMasterDataProvider master,
        ILogger<EnterFieldService> logger)
    {
        _characters = characters;
        _redis = redis;
        _master = master;
        _logger = logger;
    }

    public async Task<EnterFieldResult> EnterAsync(Int64 accountId, Int32 worldId, String nickName, UserInfo userInfo)
    {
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

        if (userInfo.Status == (Int32)CharacterStatus.EnterField)
        {
            _logger.LogError("[EnterField] ErrorCode: {ErrorCode}", ErrorCode.DuplicatedLogin);
            return new EnterFieldResult { Result = ErrorCode.DuplicatedLogin };
        }

        userInfo.CharacterId = charInfo.CharacterId;
        userInfo.NickName = nickName;
        userInfo.WorldId = (Int16)worldId;
        userInfo.AuthTokenForField = Security.CreateAuthToken();
        userInfo.Status = (Int32)CharacterStatus.EnterField;
        userInfo.FieldChannelNum = charInfo.ChannelNum;

        errorCode = await _redis.SetChangeUserInfo(accountId, userInfo);
        if (errorCode != ErrorCode.None)
        {
            return new EnterFieldResult { Result = errorCode };
        }

        return new EnterFieldResult
        {
            Result = ErrorCode.None,
            EnterFieldToken = userInfo.AuthTokenForField,
            WorldAddressIp = worldInfo.GateWayIp,
            WorldAddressPort = worldInfo.GateWayPort
        };
    }
}
