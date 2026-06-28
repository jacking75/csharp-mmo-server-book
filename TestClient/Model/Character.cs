using System.Collections.Generic;

namespace TestClient.Model;

/// <summary>플레이어 캐릭터. JSON 세이브 파일에 저장/로드된다.</summary>
public sealed class Character
{
    public string Name { get; set; }
    public Gender Gender { get; set; }
    public CharacterClass Class { get; set; }

    /// <summary>슬롯별 착용 장비 인덱스. 0 = 미착용, 1~3 = 장비 종류.</summary>
    public Dictionary<EquipSlot, int> Equipment { get; set; } = new();

    /// <summary>JSON 역직렬화용.</summary>
    public Character() { }

    public Character(string name, Gender gender, CharacterClass cls)
    {
        Name = name;
        Gender = gender;
        Class = cls;
        NormalizeEquipment();
    }

    /// <summary>클래스 기본 장비를 착용한 캐릭터를 생성한다.</summary>
    public static Character Create(string name, Gender gender, CharacterClass cls)
    {
        var c = new Character(name, gender, cls);
        foreach (var (slot, index) in GameInfo.DefaultLoadout(cls))
            c.Equipment[slot] = index;
        return c;
    }

    /// <summary>모든 슬롯이 존재하도록 보정한다(역직렬화 시 누락 방지).</summary>
    public void NormalizeEquipment()
    {
        foreach (var slot in GameInfo.Slots)
            Equipment.TryAdd(slot, 0);
    }
}
