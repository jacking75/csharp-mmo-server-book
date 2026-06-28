namespace TestClient.Model;

public enum Gender
{
    Male,
    Female,
}

public enum CharacterClass
{
    Warrior,
    Mage,
    Archer,
}

/// <summary>장비를 교체할 수 있는 5개 부위.</summary>
public enum EquipSlot
{
    Hat,    // 모자
    Top,    // 상의
    Bottom, // 하의
    Shield, // 왼손 방어구
    Weapon, // 오른손 무기
}
