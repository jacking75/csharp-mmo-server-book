using System;

namespace LoginServer.Domain;

// GameDB에서 조회하는 캐릭터 읽기 모델.

public class Character
{
    public Int64 CharacterId { get; set; }
    public Int64 AccountId { get; set; }
    public Int32 Level { get; set; }
    public String Nickname { get; set; }
    public Byte BodyType { get; set; }
    public Byte ClassCode { get; set; }
}

public class CharacterLook
{
    public Int64 CharacterId { get; set; }
    public Int32 Eye { get; set; }
    public Int32 HairStyle { get; set; }
    public Int32 Mustache { get; set; }
    public Int32 Cloak { get; set; }
    public Int32 Pants { get; set; }
    public Int32 Dress { get; set; }
    public Int32 Armor { get; set; }
    public Int32 Helmet { get; set; }
}

public class CharacterCreationDefaults
{
    public SharedProtocol.HairStyleOption[] HairStyles { get; init; } = [];
    public Byte BodyType { get; init; }
    public Byte ClassCode { get; init; }
    public Int32 Eye { get; init; }
    public Int32 HairStyle { get; init; }
    public Int32 Mustache { get; init; }
    public Int32 Cloak { get; init; }
    public Int32 Pants { get; init; }
    public Int32 Dress { get; init; }
    public Int32 Armor { get; init; }
    public Int32 Helmet { get; init; }
}
