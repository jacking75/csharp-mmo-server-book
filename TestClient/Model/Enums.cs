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

/// <summary>장비를 교체할 수 있는 7개 부위.</summary>
public enum EquipSlot
{
    Hat,       // 모자
    Top,       // 상의
    Bottom,    // 하의
    Shield,    // 왼손 방어구
    Weapon,    // 오른손 무기
    Accessory, // 장신구
    Gem,       // 보석
}

/// <summary>인벤토리 탭 분류. 여러 EquipSlot을 하나의 탭으로 묶는다.</summary>
public enum ItemCategory
{
    All,
    Weapon,
    Armor,
    Accessory,
    Gem,
    Material,  // 장착할 수 없는 드롭 재료
}
