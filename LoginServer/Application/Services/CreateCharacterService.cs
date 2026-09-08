using System;
using System.Threading.Tasks;
using LoginServer.Application.Ports;
using LoginServer.Domain;
using Microsoft.Extensions.Logging;
using SharedProtocol;

namespace LoginServer.Application.Services;

public class CreateCharacterService
{
    private readonly ICharacterInfoClient _characters;
    private readonly IMasterDataProvider _master;
    private readonly ILogger<CreateCharacterService> _logger;

    public CreateCharacterService(ICharacterInfoClient characters, IMasterDataProvider master,
        ILogger<CreateCharacterService> logger)
    {
        _characters = characters;
        _master = master;
        _logger = logger;
    }

    public async Task<ErrorCode> CreateAsync(Int64 accountId, Int32 worldId, CreateCharacterInfo info)
    {
        if (info is null || string.IsNullOrWhiteSpace(info.Nickname) || info.Nickname.Trim().Length > 8
            || !Enum.IsDefined((CharacterBodyType)info.BodyType) || !Enum.IsDefined((CharacterClassCode)info.ClassCode))
        {
            return ErrorCode.CreateCharacterFailException;
        }

        if (!_master.TryGetWorldInfo(worldId, out _))
        {
            return ErrorCode.InvalidWorld;
        }

        var response = await _characters.CreateAsync(worldId, accountId, info, Guid.NewGuid().ToString("N"));
        var errorCode = CharacterServiceErrorMapper.ToLoginError(response.Result, response.CharacterErrorCode);
        if (errorCode != ErrorCode.None)
        {
            _logger.LogError("[CreateCharacter] ErrorCode: {ErrorCode}", errorCode);
            return errorCode;
        }

        _logger.LogInformation("[CreateCharacter] AccountId: {AccountId}, WorldId: {WorldId}, Nickname: {Nickname}",
            accountId, worldId, info.Nickname);
        return ErrorCode.None;
    }

}
