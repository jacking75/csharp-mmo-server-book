using System;
using LoginServer.Domain;

namespace LoginServer.Api.Dto;

public class PkCharacterCreationDefaultsReq
{
    public Int64 AccountId { get; set; }
    public String AuthToken { get; set; }
}

public class PkCharacterCreationDefaultsRes
{
    public ErrorCode Result { get; set; }
    public CharacterCreationDefaultsDto Defaults { get; set; }
}

public class CharacterCreationDefaultsDto
{
    public SharedProtocol.HairStyleOption[] HairStyles { get; set; } = [];
    public Byte BodyType { get; set; }
    public Byte ClassCode { get; set; }
    public Int32 Eye { get; set; }
    public Int32 HairStyle { get; set; }
    public Int32 Mustache { get; set; }
    public Int32 Cloak { get; set; }
    public Int32 Pants { get; set; }
    public Int32 Dress { get; set; }
    public Int32 Armor { get; set; }
    public Int32 Helmet { get; set; }
}
