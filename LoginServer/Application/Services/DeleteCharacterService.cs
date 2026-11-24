using System;
using System.Linq;
using System.Threading.Tasks;
using LoginServer.Application.Ports;
using LoginServer.Domain;
using Microsoft.Extensions.Logging;

namespace LoginServer.Application.Services;

public class DeleteCharacterService
{
    private readonly ICharacterInfoClient _characters;
    private readonly IMasterDataProvider _master;
    private readonly ILogger<DeleteCharacterService> _logger;

    public DeleteCharacterService(ICharacterInfoClient characters, IMasterDataProvider master, ILogger<DeleteCharacterService> logger)
    {
        _characters = characters;
        _master = master;
        _logger = logger;
    }

    public async Task<ErrorCode> DeleteAsync(Int64 accountId, String nickName, Int32 worldId)
    {
        if (!_master.TryGetWorldInfo(worldId, out _))
        {
            return ErrorCode.InvalidWorld;
        }

        var list = await _characters.ListAsync(worldId, accountId);
        var errorCode = CharacterServiceErrorMapper.ToLoginError(list.Result, list.CharacterErrorCode);
        if (errorCode != ErrorCode.None)
        {
            _logger.LogError("[DeleteCharacter] ErrorCode: {ErrorCode}", errorCode);
            return errorCode;
        }

        var character = list.Data.Characters.SingleOrDefault(x => x.Nickname == nickName);
        if (character is null)
        {
            return ErrorCode.CharacterNotExist;
        }

        // 다음 Login API 프로토콜 개정에서 클라이언트 RequestId를 받아 재시도도 같은 DB 영수증을 쓰게 한다.
        var response = await _characters.DeleteAsync(worldId, accountId, character.CharacterId, nickName, Guid.NewGuid().ToString("N"));
        errorCode = CharacterServiceErrorMapper.ToLoginError(response.Result, response.CharacterErrorCode);
        if (errorCode != ErrorCode.None)
        {
            _logger.LogError("[DeleteCharacter] ErrorCode: {ErrorCode}", errorCode);
            return errorCode;
        }

        _logger.LogInformation("[DeleteCharacter] NickName: {NickName}, WorldId: {WorldId}", nickName, worldId);
        return ErrorCode.None;
    }
}
