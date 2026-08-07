namespace LoginServer.Domain;

public enum CharacterStatus
{
    None = 0,
    EnterField = 1,
}

public enum ItemStatus
{
    None = 0,
    ItemDelete = 1,
}

// 주의: 값은 MasterDB.CharacterBasicLook.Type 컬럼 값과 일치해야 한다.
// (WeaponItemType / LookItemType 모두 동일한 Type 코드 공간을 공유하므로 값이 겹치면 안 된다.)
public enum WeaponItemType
{
    None = 0,
    Armor = 1,
    Helmet = 2,
}

// 주의: 값은 MasterDB.CharacterBasicLook.Type 컬럼 값과 일치해야 한다.
public enum LookItemType
{
    None = 0,
    HairStyle = 3,
    Cloak = 4,
    Dress = 5,
    Pants = 6,
    Mustache = 7,
}

// 주의: 값은 MasterDB.CharacterInfo.Code 값과 일치해야 한다.
public enum CreateCharacterData
{
    BasicMode = 0,
}
