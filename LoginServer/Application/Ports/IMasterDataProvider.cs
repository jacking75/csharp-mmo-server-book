using System;
using System.Collections.Generic;
using LoginServer.Domain;

namespace LoginServer.Application.Ports;

public interface IMasterDataProvider
{
    MasterWorldData GetWorldInfo(Int32 worldId);

    bool TryGetWorldInfo(Int32 worldId, out MasterWorldData world);

    IReadOnlyCollection<MasterWorldData> GetWorlds();

    MasterCharacterInfo GetCharacterData(Int32 code);

    ErrorCode ValidateCharacterLook(CreateCharacterInfo character);

    bool TryGetCharacterCreationDefaults(out CharacterCreationDefaults defaults);
}
