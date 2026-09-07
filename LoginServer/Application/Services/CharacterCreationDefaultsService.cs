using LoginServer.Application.Ports;
using LoginServer.Domain;

namespace LoginServer.Application.Services;

public sealed class CharacterCreationDefaultsService
{
    private readonly IMasterDataProvider _master;

    public CharacterCreationDefaultsService(IMasterDataProvider master)
    {
        _master = master;
    }

    public (ErrorCode ErrorCode, CharacterCreationDefaults Defaults) Get()
    {
        return _master.TryGetCharacterCreationDefaults(out var defaults)
            ? (ErrorCode.None, defaults)
            : (ErrorCode.CharacterCreationDefaultsUnavailable, null);
    }
}
