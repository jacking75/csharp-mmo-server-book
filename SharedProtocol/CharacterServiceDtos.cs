using System.Collections.Generic;

namespace SharedProtocol;

public enum CharacterServiceResult
{
    None = 0,
    InvalidRequest = 1,
    WorldMismatch = 2,
    NotFound = 3,
    OwnershipMismatch = 4,
    Busy = 5,
    VersionConflict = 6,
    DatabaseFailure = 7,
    Overloaded = 8,
    RequestConflict = 9,
}

public sealed class CharacterServiceResponse<T>
{
    public int Result { get; set; }
    public int CharacterErrorCode { get; set; }
    public string RequestId { get; set; } = string.Empty;
    public T? Data { get; set; }
}

public sealed class CharacterListRequest
{
    public int WorldId { get; set; }
    public long AccountId { get; set; }
    public bool Refresh { get; set; }
}

public sealed class CharacterCreateRequest
{
    public int WorldId { get; set; }
    public long AccountId { get; set; }
    public string RequestId { get; set; } = string.Empty;
    public CharacterCreateData Character { get; set; } = new();
}

public sealed class CharacterDeleteRequest
{
    public int WorldId { get; set; }
    public long AccountId { get; set; }
    public string RequestId { get; set; } = string.Empty;
    public long CharacterId { get; set; }
    public string NickName { get; set; } = string.Empty;
}

public sealed class CharacterEntryRequest
{
    public int WorldId { get; set; }
    public long AccountId { get; set; }
    public string NickName { get; set; } = string.Empty;
}

public sealed class CharacterDefaultsRequest
{
    public int WorldId { get; set; }
}

public sealed class CharacterCreateData
{
    public string Nickname { get; set; } = string.Empty;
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

public sealed class CharacterListData
{
    public List<CharacterSummary> Characters { get; set; } = [];
    public List<CharacterAppearance> Looks { get; set; } = [];
}

public sealed class CharacterSummary
{
    public long CharacterId { get; set; }
    public long AccountId { get; set; }
    public int Level { get; set; }
    public string Nickname { get; set; } = string.Empty;
    public byte BodyType { get; set; }
    public byte ClassCode { get; set; }
}

public sealed class CharacterAppearance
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

public sealed class CharacterEntryData
{
    public long AccountId { get; set; }
    public long CharacterId { get; set; }
    public short ChannelNum { get; set; }
    public int MapId { get; set; }
}

public sealed class HairStyleOption
{
    public int Code { get; set; }
    public string Name { get; set; } = string.Empty;
    public int ImageNumber { get; set; }
}

public sealed class CharacterDefaultsData
{
    public HairStyleOption[] HairStyles { get; set; } = [];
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
