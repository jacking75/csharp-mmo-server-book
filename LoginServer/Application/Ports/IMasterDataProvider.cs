using System;
using System.Collections.Generic;
using LoginServer.Domain;

namespace LoginServer.Application.Ports;

public interface IMasterDataProvider
{
    MasterWorldData GetWorldInfo(Int32 worldId);

    IReadOnlyCollection<MasterWorldData> GetWorlds();

    MasterCharacterInfo GetCharacterData(Int32 code);

    ErrorCode ValidateCharacterLook(CreateCharacterInfo character);
}
