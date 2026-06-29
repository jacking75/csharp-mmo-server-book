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
        var errorCode = _master.ValidateCharacterLook(info);
        if (errorCode != ErrorCode.None)
        {
            _logger.LogError("[CreateCharacter] invalid look. ErrorCode: {ErrorCode}", errorCode);
            return errorCode;
        }

        Int64 characterId = 0;
        try
        {
            (errorCode, characterId) = await _games.InsertCharacter(accountId, worldId, info);
            errorCode = await _games.InsertCharacterItem(characterId, worldId, info);
            errorCode = await _games.InsertCharacterLook(characterId, worldId, info);
        }
        catch (Exception e)
        {
            await RollbackAsync(info.Nickname, characterId, worldId);
            _logger.LogError(e, "[CreateCharacter] rollback. ErrorCode: {ErrorCode}", errorCode);
        }

        _logger.LogInformation("[CreateCharacter] AccountId: {AccountId}, WorldId: {WorldId}, Nickname: {Nickname}",
            accountId, worldId, info.Nickname);
        return ErrorCode.None;
    }

    private async Task RollbackAsync(String nickName, Int64 characterId, Int32 worldId)
    {
        await _games.DeleteCharacter(nickName, worldId);

        if (characterId != 0)
        {
            await _games.DeleteCharacterItem(characterId, worldId);
            // TODO look 정보도 지워야 한다
        }
    }
}
