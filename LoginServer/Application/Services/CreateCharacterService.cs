using System;
using System.Threading.Tasks;
using LoginServer.Application.Ports;
using LoginServer.Domain;
using Microsoft.Extensions.Logging;

namespace LoginServer.Application.Services;

public class CreateCharacterService
{
    private readonly IGameRepository _games;
    private readonly IMasterDataProvider _master;
    private readonly ILogger<CreateCharacterService> _logger;

    public CreateCharacterService(IGameRepository games, IMasterDataProvider master,
        ILogger<CreateCharacterService> logger)
    {
        _games = games;
        _master = master;
        _logger = logger;
    }

    public async Task<ErrorCode> CreateAsync(Int64 accountId, Int32 worldId, CreateCharacterInfo info)
    {
        if (info is null || string.IsNullOrWhiteSpace(info.Nickname) || info.Nickname.Trim().Length > 8)
        {
            return ErrorCode.CreateCharacterFailException;
        }

        if (!_master.TryGetWorldInfo(worldId, out _))
        {
            return ErrorCode.InvalidWorld;
        }

        var errorCode = _master.ValidateCharacterLook(info);
        if (errorCode != ErrorCode.None)
        {
            _logger.LogError("[CreateCharacter] invalid look. ErrorCode: {ErrorCode}", errorCode);
            return errorCode;
        }

        (errorCode, _) = await _games.CreateCharacterWithDefaults(accountId, worldId, info);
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
