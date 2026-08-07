using System;
using System.Threading.Tasks;
using LoginServer.Application.Ports;
using LoginServer.Domain;
using Microsoft.Extensions.Logging;

namespace LoginServer.Application.Services;

public class EnterFieldService
{
    private readonly IGameRepository _games;
    private readonly IRedisStore _redis;
    private readonly IMasterDataProvider _master;
    private readonly ILogger<EnterFieldService> _logger;

    public EnterFieldService(IGameRepository games, IRedisStore redis, IMasterDataProvider master,
        ILogger<EnterFieldService> logger)
    {
        _games = games;
        _redis = redis;
        _master = master;
        _logger = logger;
    }

    public async Task<EnterFieldResult> EnterAsync(Int64 accountId, Int32 worldId, String nickName, UserInfo userInfo)
    {
        var (errorCode, charInfo) = await _games.GetEnterFieldInfo(nickName, worldId);
        if (errorCode != ErrorCode.None)
        {
            return new EnterFieldResult { Result = errorCode };
        }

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

        var worldInfo = _master.GetWorldInfo(worldId);

        return new EnterFieldResult
        {
            Result = ErrorCode.None,
            EnterFieldToken = userInfo.AuthTokenForField,
            WorldAddressIp = worldInfo.GateWayIp,
            WorldAddressPort = worldInfo.GateWayPort
        };
    }
}
