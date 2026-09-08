using System.Collections.Generic;
using Microsoft.Xna.Framework;

namespace TestClient.Model;

/// <summary>열거형을 화면 표시용 한글 이름/색으로 바꿔주는 헬퍼.</summary>
public static class GameInfo
{
    public static readonly Gender[] Genders = { Gender.Male, Gender.Female };
    public static readonly CharacterClass[] Classes = { CharacterClass.Warrior, CharacterClass.Mage, CharacterClass.Archer };
    public static readonly EquipSlot[] Slots = { EquipSlot.Hat, EquipSlot.Top, EquipSlot.Bottom, EquipSlot.Shield, EquipSlot.Weapon };

    /// <summary>한 슬롯당 장비 종류 수 (1~3, 0은 미착용).</summary>
    public const int ItemsPerSlot = 3;

    public static string Name(Gender g) => g switch
    {
        Gender.Male => "남성",
        Gender.Female => "여성",
        _ => g.ToString(),
    };

    public static string Name(CharacterClass c) => c switch
    {
        CharacterClass.Warrior => "전사",
        CharacterClass.Mage => "마법사",
        CharacterClass.Archer => "궁수",
        _ => c.ToString(),
    };

    public static string Name(EquipSlot s) => s switch
    {
        EquipSlot.Hat => "모자",
        EquipSlot.Top => "상의",
        EquipSlot.Bottom => "하의",
        EquipSlot.Shield => "왼손 방어구",
        EquipSlot.Weapon => "오른손 무기",
        _ => s.ToString(),
    };

    /// <summary>장비 미리보기에서 사용하는 변형 이름. 0은 미착용이다.</summary>
    public static string EquipmentVariantName(int value) => value switch
    {
        0 => "없음",
        1 => "전사형",
        2 => "마법형",
        3 => "궁수형",
        _ => value.ToString(),
    };

    /// <summary>클래스별 기본 의상(튜닉) 색. 외형을 클래스별로 구분하는 데 사용.</summary>
    public static Color ClassColor(CharacterClass c) => c switch
    {
        CharacterClass.Warrior => new Color(192, 57, 43),
        CharacterClass.Mage => new Color(41, 128, 185),
        CharacterClass.Archer => new Color(39, 174, 96),
        _ => Color.White,
    };

    /// <summary>클래스별 기본 장비 세트. 생성 시/미리보기에 적용해 클래스를 외형으로 구분한다.</summary>
    public static Dictionary<EquipSlot, int> DefaultLoadout(CharacterClass c) => c switch
    {
        // 슬롯별 1/2/3 변형은 각각 전사/마법사/궁수 테마로 디자인되어 있다.
        CharacterClass.Warrior => new()
        {
            [EquipSlot.Hat] = 1, [EquipSlot.Top] = 1, [EquipSlot.Bottom] = 1,
            [EquipSlot.Shield] = 1, [EquipSlot.Weapon] = 1,
        },
        CharacterClass.Mage => new()
        {
            [EquipSlot.Hat] = 2, [EquipSlot.Top] = 2, [EquipSlot.Bottom] = 2,
            [EquipSlot.Shield] = 2, [EquipSlot.Weapon] = 2,
        },
        CharacterClass.Archer => new()
        {
            [EquipSlot.Hat] = 3, [EquipSlot.Top] = 3, [EquipSlot.Bottom] = 3,
            [EquipSlot.Shield] = 0, [EquipSlot.Weapon] = 3,
        },
        _ => new(),
    };

    /// <summary>텍스처 키 접두어. PNG 파일명 규칙과 일치.</summary>
    public static string TexturePrefix(EquipSlot s) => s switch
    {
        EquipSlot.Hat => "hat",
        EquipSlot.Top => "top",
        EquipSlot.Bottom => "bottom",
        EquipSlot.Shield => "shield",
        EquipSlot.Weapon => "weapon",
        _ => s.ToString().ToLowerInvariant(),
    };
}
