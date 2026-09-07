using System;
using System.Threading.Tasks;
using LoginServer.Application.Ports;
using LoginServer.Domain;
using Microsoft.Extensions.Logging;

namespace LoginServer.Application.Services;

public class DeleteCharacterService
{
    private readonly IGameRepository _games;
    private readonly IMasterDataProvider _master;
    private readonly ILogger<DeleteCharacterService> _logger;

    public DeleteCharacterService(IGameRepository games, IMasterDataProvider master, ILogger<DeleteCharacterService> logger)
    {
        _games = games;
        _master = master;
        _logger = logger;
    }

    public async Task<ErrorCode> DeleteAsync(Int64 accountId, String nickName, Int32 worldId)
    {
        if (!_master.TryGetWorldInfo(worldId, out _))
        {
            return ErrorCode.InvalidWorld;
        }

        var errorCode = await _games.ValidCharacterId(accountId, nickName, worldId);
        if (errorCode != ErrorCode.None)
        {
            _logger.LogError("[DeleteCharacter] ErrorCode: {ErrorCode}", errorCode);
            return errorCode;
        }

        errorCode = await _games.MarkCharacterDeleted(accountId, nickName, worldId, ItemStatus.ItemDelete);
        if (errorCode != ErrorCode.None)
        {
            _logger.LogError("[DeleteCharacter] ErrorCode: {ErrorCode}", errorCode);
            return errorCode;
        }

        _logger.LogInformation("[DeleteCharacter] NickName: {NickName}, WorldId: {WorldId}", nickName, worldId);
        return ErrorCode.None;
    }
}
