using System.Threading;
using System.Threading.Tasks;
using LoginServer.Domain;
using LoginServer.Application;
using SharedProtocol;

namespace LoginServer.Application.Ports;

public interface ICharacterInfoClient
{
    Task<CharacterServiceResponse<CharacterListData>> ListAsync(int worldId, long accountId, CancellationToken token = default);
    Task<CharacterServiceResponse<CharacterDefaultsData>> DefaultsAsync(int worldId, CancellationToken token = default);

    Task<CharacterServiceResponse<long>> CreateAsync(int worldId, long accountId, CreateCharacterInfo info, string requestId,
        CancellationToken token = default);

    Task<CharacterServiceResponse<object>> DeleteAsync(int worldId, long accountId, long characterId, string nickName, string requestId,
        CancellationToken token = default);

    Task<CharacterServiceResponse<CharacterEntryData>> EntryAsync(int worldId, long accountId, string nickName,
        CancellationToken token = default);
}
