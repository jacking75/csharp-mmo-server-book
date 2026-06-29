using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using LoginServer.Application;
using LoginServer.Application.Ports;
using LoginServer.Domain;
using Microsoft.Extensions.Logging;
using MySqlConnector;
using SqlKata.Compilers;
using SqlKata.Execution;

namespace LoginServer.Infrastructure.Database;

public class GameRepository : IGameRepository
{
    private readonly IMasterDataProvider _master;
    private readonly ILogger<GameRepository> _logger;
    private readonly Compiler _compiler = new MySqlCompiler();

    public GameRepository(IMasterDataProvider master, ILogger<GameRepository> logger)
    {
        _master = master;
        _logger = logger;
    }

    public async Task<(ErrorCode ErrorCode, IEnumerable<Character> Characters)> GetCharacterList(Int32 worldId,
        Int64 accountId)
    {
        try
        {
            using var db = GameDb(worldId);
            var characters = await db.Query("Character")
                .Where("AccountId", accountId)
                .WhereNot("IsStatus", 1)
                .Select("Level", "Nickname", "CharacterId", "AccountId")
                .GetAsync<Character>();

            return (ErrorCode.None, characters);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[GameRepository.GetCharacterList] ErrorCode: {ErrorCode}",
                ErrorCode.GetCharacterInfoFail);
            return (ErrorCode.GetCharacterInfoFail, null);
        }
    }

    public async Task<(ErrorCode ErrorCode, List<CharacterLook> Looks)> GetCharacterLookList(Int32 worldId,
        List<Int64> characterIdList)
    {
        try
        {
            using var db = GameDb(worldId);
            var looks = await db.Query("CharacterLook")
                .WhereIn("CharacterId", characterIdList)
                .Where("IsDelete", false)
                .Select("CharacterId", "Eye", "HairStyle", "Mustache", "Cloak", "Pants", "Dress", "Helmet", "Armor")
                .GetAsync<CharacterLook>();

            return (ErrorCode.None, looks.ToList());
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[GameRepository.GetCharacterLookList] ErrorCode: {ErrorCode}",
                ErrorCode.GetCharacterInfoFail);
            return (ErrorCode.GetCharacterInfoFail, null);
        }
    }

    public async Task<(ErrorCode ErrorCode, Int64 CharacterId)> InsertCharacter(Int64 accountId, Int32 worldId,
        CreateCharacterInfo character)
    {
        try
        {
            var basic = _master.GetCharacterData((Int32)CreateCharacterData.BasicMode);

            using var db = GameDb(worldId);
            var characterId = await db.Query("Character").InsertGetIdAsync<Int64>(new
            {
                AccountId = accountId,
                Nickname = character.Nickname,
                basic.Exp,
                basic.Level,
                basic.Hp,
                basic.Mp,
                basic.LocationX,
                basic.LocationY,
                basic.Gold
            });

            return (ErrorCode.None, characterId);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[GameRepository.InsertCharacter] ErrorCode: {ErrorCode}",
                ErrorCode.CreateCharacterFailException);
            return (ErrorCode.CreateCharacterFailException, -1);
        }
    }

    public async Task<ErrorCode> InsertCharacterItem(Int64 characterId, Int32 worldId, CreateCharacterInfo character)
    {
        try
        {
            var codes = new[]
            {
                character.Dress, character.Pants, character.HairStyle, character.Mustache,
                character.Cloak, character.Helmet, character.Armor
            };
            var rows = codes.Select(code => new Object[] { characterId, code });

            using var db = GameDb(worldId);
            await db.Query("CharacterItem").InsertAsync(new[] { "CharacterId", "Code" }, rows);

            return ErrorCode.None;
        }
        catch (Exception e)
        {
            _logger.LogError(e, "[GameRepository.InsertCharacterItem] ErrorCode: {ErrorCode}",
                ErrorCode.CreateCharacterRollbackFail);
            return ErrorCode.CreateCharacterRollbackFail;
        }
    }

    public async Task<ErrorCode> InsertCharacterLook(Int64 characterId, Int32 worldId, CreateCharacterInfo character)
    {
        try
        {
            using var db = GameDb(worldId);
            await db.Query("CharacterLook").InsertAsync(new
            {
                CharacterId = characterId,
                character.Dress,
                character.Pants,
                character.Eye,
                character.HairStyle,
                character.Mustache,
                character.Cloak,
                character.Helmet,
                character.Armor
            });

            return ErrorCode.None;
        }
        catch (Exception e)
        {
            _logger.LogError(e, "[GameRepository.InsertCharacterLook] ErrorCode: {ErrorCode}",
                ErrorCode.CreateCharacterRollbackFail);
            return ErrorCode.CreateCharacterRollbackFail;
        }
    }

    public async Task<ErrorCode> DeleteCharacter(String nickName, Int32 worldId)
    {
        try
        {
            using var db = GameDb(worldId);
            await db.Query("Character").Where("NickName", nickName).DeleteAsync();
            return ErrorCode.None;
        }
        catch (Exception e)
        {
            _logger.LogError(e, "[GameRepository.DeleteCharacter] ErrorCode: {ErrorCode}",
                ErrorCode.CreateCharacterRollbackFail);
            return ErrorCode.CreateCharacterRollbackFail;
        }
    }

    public async Task<ErrorCode> DeleteCharacterItem(Int64 characterId, Int32 worldId)
    {
        try
        {
            using var db = GameDb(worldId);
            await db.Query("CharacterItem").Where("CharacterId", characterId).DeleteAsync();
            return ErrorCode.None;
        }
        catch (Exception e)
        {
            _logger.LogError(e, "[GameRepository.DeleteCharacterItem] ErrorCode: {ErrorCode}",
                ErrorCode.CreateCharacterRollbackFail);
            return ErrorCode.CreateCharacterRollbackFail;
        }
    }

    public async Task<ErrorCode> ValidCharacterId(Int64 accountId, String nickName, Int32 worldId)
    {
        try
        {
            using var db = GameDb(worldId);
            var ownerAccountId = await db.Query("Character")
                .Where("NickName", nickName)
                .Select("AccountId")
                .FirstOrDefaultAsync<Int64>();

            if (ownerAccountId != accountId)
            {
                _logger.LogError("[GameRepository.ValidCharacterId] ErrorCode: {ErrorCode}",
                    ErrorCode.AccountIdMismatch);
                return ErrorCode.AccountIdMismatch;
            }

            return ErrorCode.None;
        }
        catch (Exception e)
        {
            _logger.LogError(e, "[GameRepository.ValidCharacterId] ErrorCode: {ErrorCode}",
                ErrorCode.DeleteCharacterFail);
            return ErrorCode.DeleteCharacterFail;
        }
    }

    public async Task<ErrorCode> MarkCharacterDeleted(Int64 accountId, String nickName, Int32 worldId,
        ItemStatus itemStatus)
    {
        try
        {
            using var db = GameDb(worldId);

            var characterId = await db.Query("Character")
                .Where("NickName", nickName)
                .Select("CharacterId")
                .FirstOrDefaultAsync<Int64>();

            if (characterId == 0)
            {
                return ErrorCode.CharacterNotExist;
            }

            await db.Query("Character").Where("CharacterId", characterId).UpdateAsync(new { IsDelete = 1 });
            await db.Query("CharacterLook").Where("CharacterId", characterId).UpdateAsync(new { IsDelete = 1 });
            await db.Query("CharacterItem").Where("CharacterId", characterId)
                .UpdateAsync(new { Status = (Int32)itemStatus });

            return ErrorCode.None;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[GameRepository.MarkCharacterDeleted] ErrorCode: {ErrorCode}",
                ErrorCode.DeleteCharacterFail);
            return ErrorCode.DeleteCharacterFail;
        }
    }

    public async Task<(ErrorCode ErrorCode, EnterFieldCharacterInfo Info)> GetEnterFieldInfo(String nickName,
        Int32 worldId)
    {
        try
        {
            using var db = GameDb(worldId);
            var info = await db.Query("Character")
                .Where("Nickname", nickName)
                .Where("IsDelete", 0)
                .Select("AccountId", "CharacterId", "ChannelNum")
                .FirstOrDefaultAsync<EnterFieldCharacterInfo>();

            if (info is null)
            {
                return (ErrorCode.CharacterNotExist, null);
            }

            return (ErrorCode.None, info);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[GameRepository.GetEnterFieldInfo] ErrorCode: {ErrorCode}",
                ErrorCode.CharacterNotExist);
            return (ErrorCode.CharacterNotExist, null);
        }
    }

    private QueryFactory GameDb(Int32 worldId)
    {
        var world = _master.GetWorldInfo(worldId);
        return new QueryFactory(new MySqlConnection(world.ConnectionString), _compiler);
    }
}
