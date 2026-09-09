using System;
using System.Collections.Generic;
using SharedProtocol;

namespace TestClient.Networking;

public enum OnlineConnectionState
{
    LoggedOut,
    CharacterSelection,
    IssuingFieldToken,
    ConnectingGateway,
    AuthenticatingGateway,
    WaitingForField,
    InField,
    Leaving,
}

public sealed class OnlineSession
{
    public long Generation { get; private set; }
    public long AccountId { get; set; }
    public string AuthToken { get; set; } = string.Empty;
    public List<WorldSummaryDto> Worlds { get; set; } = [];
    public int? SelectedWorldId { get; set; }
    public List<OnlineCharacter> Characters { get; set; } = [];
    public long? SelectedCharacterId { get; set; }
    public CharacterCreationDefaultsDto CreationDefaults { get; set; }
    public OnlineConnectionState State { get; set; } = OnlineConnectionState.LoggedOut;
    public FieldEnterResponse FieldEntry { get; set; }

    // 재접속하려면 어디로 다시 붙어야 하는지를 기억해야 한다(N05).
    public string GatewayHost { get; set; } = string.Empty;
    public int GatewayPort { get; set; }

    public void Reset()
    {
        Generation++;
        AccountId = 0;
        AuthToken = string.Empty;
        Worlds.Clear();
        SelectedWorldId = null;
        Characters.Clear();
        SelectedCharacterId = null;
        CreationDefaults = null;
        FieldEntry = null;
        GatewayHost = string.Empty;
        GatewayPort = 0;
        State = OnlineConnectionState.LoggedOut;
    }
}

public sealed class WorldSummaryDto
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
}

public sealed class OnlineCharacter
{
    public long CharacterId { get; set; }
    public string NickName { get; set; } = string.Empty;
    public int Level { get; set; }
    public byte BodyType { get; set; }
    public byte ClassCode { get; set; }
}

public sealed class CharacterCreationDefaultsDto
{
    public byte BodyType { get; set; }
    public byte ClassCode { get; set; }
    public int Eye { get; set; }
    public int HairStyle { get; set; }
    public int Mustache { get; set; }
    public int Cloak { get; set; }
    public int Pants { get; set; }
    public int Dress { get; set; }
    public int Armor { get; set; }
    public int Helmet { get; set; }
}

public sealed class OnlineCharacterLook
{
    public long CharacterId { get; set; }
    public int Eye { get; set; }
    public int HairStyle { get; set; }
    public int Mustache { get; set; }
    public int Cloak { get; set; }
    public int Pants { get; set; }
    public int Dress { get; set; }
    public int Armor { get; set; }
    public int Helmet { get; set; }
}
