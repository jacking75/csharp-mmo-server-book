using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using LoginServer.Application.Ports;
using LoginServer.Domain;
using Microsoft.Extensions.Logging;

namespace LoginServer.Application.Services;

public class CharacterListService
{
    private readonly IGameRepository _games;
    private readonly ILogger<CharacterListService> _logger;

    public CharacterListService(IGameRepository games, ILogger<CharacterListService> logger)
    {
        _games = games;
        _logger = logger;
    }

    public async Task<CharacterListResult> GetAsync(Int32 worldId, Int64 accountId)
    {
        var (errorCode, characters) = await _games.GetCharacterList(worldId, accountId);
        if (errorCode != ErrorCode.None)
        {
            _logger.LogError("[CharacterList] ErrorCode: {ErrorCode}", errorCode);
            return new CharacterListResult { Result = errorCode };
        }

        var characterIdList = characters.Select(c => c.CharacterId).ToList();

        var (lookError, looks) = await _games.GetCharacterLookList(worldId, characterIdList);
        if (lookError != ErrorCode.None)
        {
            _logger.LogError("[CharacterList] look ErrorCode: {ErrorCode}", lookError);
            return new CharacterListResult { Result = lookError };
        }

        return new CharacterListResult { Result = ErrorCode.None, Characters = characters, Looks = looks };
    }
}
