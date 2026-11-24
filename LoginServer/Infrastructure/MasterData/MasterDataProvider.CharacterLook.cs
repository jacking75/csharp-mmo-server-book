using System;
using System.Linq;
using LoginServer.Application;
using LoginServer.Domain;
using Microsoft.Extensions.Logging;

namespace LoginServer.Infrastructure.MasterData;

// 캐릭터 외형 검증과 생성 기본값.
public partial class MasterDataProvider
{
    public ErrorCode ValidateCharacterLook(CreateCharacterInfo character)
    {
        if (GetBasicLookType(character.Armor) != (Int32)WeaponItemType.Armor)
        {
            return LookMismatch(ErrorCode.CharacterArmorTypeMisMatch);
        }

        if (GetBasicLookType(character.Helmet) != (Int32)WeaponItemType.Helmet)
        {
            return LookMismatch(ErrorCode.CharacterHelmetTypeMisMatch);
        }

        if (GetBasicLookType(character.HairStyle) != (Int32)LookItemType.HairStyle)
        {
            return LookMismatch(ErrorCode.CharacterHairCodeMisMatch);
        }

        if (GetBasicLookType(character.Cloak) != (Int32)LookItemType.Cloak)
        {
            return LookMismatch(ErrorCode.CharacterCloakCodeMisMatch);
        }

        if (GetBasicLookType(character.Dress) != (Int32)LookItemType.Dress)
        {
            return LookMismatch(ErrorCode.CharacterDressCodeMisMatch);
        }

        if (GetBasicLookType(character.Pants) != (Int32)LookItemType.Pants)
        {
            return LookMismatch(ErrorCode.CharacterPantsCodeMisMatch);
        }

        if (GetBasicLookType(character.Mustache) != (Int32)LookItemType.Mustache)
        {
            return LookMismatch(ErrorCode.CharacterMustacheCodeMisMatch);
        }

        return ErrorCode.None;
    }

    public bool TryGetCharacterCreationDefaults(out CharacterCreationDefaults defaults)
    {
        if (!TryGetFirstItemCode((Int32)WeaponItemType.Armor, out var armor)
            || !TryGetFirstItemCode((Int32)WeaponItemType.Helmet, out var helmet)
            || !TryGetFirstItemCode((Int32)LookItemType.HairStyle, out var hairStyle)
            || !TryGetFirstItemCode((Int32)LookItemType.Cloak, out var cloak)
            || !TryGetFirstItemCode((Int32)LookItemType.Dress, out var dress)
            || !TryGetFirstItemCode((Int32)LookItemType.Pants, out var pants)
            || !TryGetFirstItemCode((Int32)LookItemType.Mustache, out var mustache))
        {
            defaults = null;
            return false;
        }

        defaults = new CharacterCreationDefaults
        {
            Eye = 0,
            Armor = armor,
            Helmet = helmet,
            HairStyle = hairStyle,
            Cloak = cloak,
            Dress = dress,
            Pants = pants,
            Mustache = mustache,
        };

        return ValidateCharacterLook(new CreateCharacterInfo
        {
            Eye = defaults.Eye,
            Armor = defaults.Armor,
            Helmet = defaults.Helmet,
            HairStyle = defaults.HairStyle,
            Cloak = defaults.Cloak,
            Dress = defaults.Dress,
            Pants = defaults.Pants,
            Mustache = defaults.Mustache,
        }) == ErrorCode.None;
    }

    private ErrorCode LookMismatch(ErrorCode errorCode)
    {
        _logger.LogError("[MasterDataProvider.ValidateCharacterLook] ErrorCode: {ErrorCode}", errorCode);
        return errorCode;
    }

    private Int32 GetBasicLookType(Int32 code)
    {
        return _basicLookDataDic.TryGetValue(code, out var look) ? look.Type : 0;
    }

    private bool TryGetFirstItemCode(Int32 type, out Int32 code)
    {
        foreach (var look in _basicLookDataDic.Values.OrderBy(look => look.Code))
        {
            if (look.Type == type && _itemDataDic.ContainsKey(look.Code))
            {
                code = look.Code;
                return true;
            }
        }

        code = 0;
        return false;
    }
}
