using System;
using System.Collections.Generic;
using SharedProtocol;

namespace TestClient.Model;

/// <summary>플레이어 캐릭터. JSON 세이브 파일에 저장/로드된다.</summary>
public sealed class Character
{
    public string Name { get; set; }
    public Gender Gender { get; set; }
    public CharacterClass Class { get; set; }
    /// <summary>서버 외형 코드가 가리키는 그림 번호(0~4)다.</summary>
    public int HairStyle { get; set; }

    /// <summary>슬롯별 착용 외형 번호다. 0은 미착용이며 실제 범위는 장비 마스터와 리소스가 정한다.</summary>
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

    public static Character FromOnline(string name, byte bodyType, byte classCode)
    {
        var gender = Enum.IsDefined((CharacterBodyType)bodyType) ? (Gender)bodyType : Gender.Male;
        var characterClass = Enum.IsDefined((CharacterClassCode)classCode) ? (CharacterClass)classCode : CharacterClass.Warrior;
        return Create(name, gender, characterClass);
    }

    public void ApplyAppearance(PlayerAppearance appearance)
    {
        if (appearance is null) return;
        HairStyle = Math.Clamp(appearance.HairStyle, 0, 4);
        if (Enum.IsDefined((CharacterBodyType)appearance.BodyType)) Gender = (Gender)appearance.BodyType;
        if (Enum.IsDefined((CharacterClassCode)appearance.ClassCode)) Class = (CharacterClass)appearance.ClassCode;
        Equipment[EquipSlot.Hat] = appearance.Hat;
        Equipment[EquipSlot.Top] = appearance.Top;
        Equipment[EquipSlot.Bottom] = appearance.Bottom;
        Equipment[EquipSlot.Shield] = appearance.Shield;
        Equipment[EquipSlot.Weapon] = appearance.Weapon;
    }

    /// <summary>모든 슬롯이 존재하도록 보정한다(역직렬화 시 누락 방지).</summary>
    public void NormalizeEquipment()
    {
        HairStyle = Math.Clamp(HairStyle, 0, 4);
        foreach (var slot in GameInfo.Slots)
            Equipment.TryAdd(slot, 0);
    }
}
