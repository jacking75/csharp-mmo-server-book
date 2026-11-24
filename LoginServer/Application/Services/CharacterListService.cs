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
    private readonly ICharacterInfoClient _characters;
    private readonly IMasterDataProvider _master;
    private readonly ILogger<CharacterListService> _logger;

    public CharacterListService(ICharacterInfoClient characters, IMasterDataProvider master, ILogger<CharacterListService> logger)
    {
        _characters = characters;
        _master = master;
        _logger = logger;
    }

    public async Task<CharacterListResult> GetAsync(Int32 worldId, Int64 accountId)
    {
        if (!_master.TryGetWorldInfo(worldId, out _))
        {
            return new CharacterListResult { Result = ErrorCode.InvalidWorld };
        }

        var response = await _characters.ListAsync(worldId, accountId);
        var errorCode = CharacterServiceErrorMapper.ToLoginError(response.Result, response.CharacterErrorCode);
        if (errorCode != ErrorCode.None)
        {
            _logger.LogError("[CharacterList] ErrorCode: {ErrorCode}", errorCode);
            return new CharacterListResult { Result = errorCode };
        }

        return new CharacterListResult
        {
            Result = ErrorCode.None,
            Characters = response.Data.Characters.Select(x => new Character
            {
                CharacterId = x.CharacterId,
                AccountId = x.AccountId,
                Level = x.Level,
                Nickname = x.Nickname,
                BodyType = x.BodyType,
                ClassCode = x.ClassCode,
            }).ToList(),
            Looks = response.Data.Looks.Select(x => new CharacterLook
            {
                CharacterId = x.CharacterId,
                Eye = x.Eye,
                HairStyle = x.HairStyle,
                Mustache = x.Mustache,
                Cloak = x.Cloak,
                Pants = x.Pants,
                Dress = x.Dress,
                Armor = x.Armor,
                Helmet = x.Helmet,
            }).ToList()
        };
    }
}
