using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using LoginServer.Domain;

namespace LoginServer.Application.Ports;

public interface IGameRepository
{
    Task<(ErrorCode ErrorCode, IEnumerable<Character> Characters)> GetCharacterList(Int32 worldId, Int64 accountId);

    Task<(ErrorCode ErrorCode, List<CharacterLook> Looks)> GetCharacterLookList(Int32 worldId,
        List<Int64> characterIdList);

    Task<(ErrorCode ErrorCode, Int64 CharacterId)> InsertCharacter(Int64 accountId, Int32 worldId,
        CreateCharacterInfo character);

    Task<ErrorCode> InsertCharacterItem(Int64 characterId, Int32 worldId, CreateCharacterInfo character);

    Task<ErrorCode> InsertCharacterLook(Int64 characterId, Int32 worldId, CreateCharacterInfo character);

    // 캐릭터 생성 중 실패 시 롤백용 하드 삭제.
    Task<ErrorCode> DeleteCharacter(String nickName, Int32 worldId);
    Task<ErrorCode> DeleteCharacterItem(Int64 characterId, Int32 worldId);

    Task<ErrorCode> ValidCharacterId(Int64 accountId, String nickName, Int32 worldId);

    // 캐릭터 삭제 요청 처리(소프트 삭제).
    Task<ErrorCode> MarkCharacterDeleted(Int64 accountId, String nickName, Int32 worldId, ItemStatus itemStatus);

    Task<(ErrorCode ErrorCode, EnterFieldCharacterInfo Info)> GetEnterFieldInfo(String nickName, Int32 worldId);
}
