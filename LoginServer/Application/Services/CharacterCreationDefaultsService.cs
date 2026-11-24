using System.Threading.Tasks;
using LoginServer.Application.Ports;
using LoginServer.Domain;

namespace LoginServer.Application.Services;

public sealed class CharacterCreationDefaultsService
{
    private readonly ICharacterInfoClient _characters;

    public CharacterCreationDefaultsService(ICharacterInfoClient characters)
    {
        _characters = characters;
    }

    public async Task<(ErrorCode ErrorCode, CharacterCreationDefaults Defaults)> GetAsync()
    {
        // Master DB는 모든 월드가 같은 기본 외형을 쓴다. 월드별 Master가 생기면 요청 DTO에 WorldId를 추가한다.
        var response = await _characters.DefaultsAsync(1);
        var error = CharacterServiceErrorMapper.ToLoginError(response.Result, response.CharacterErrorCode);
        var defaults = response.Data;

        if (error != ErrorCode.None)
        {
            return (error == ErrorCode.CharacterServiceUnavailable ? ErrorCode.CharacterCreationDefaultsUnavailable : error, null);
        }

        return (error, new CharacterCreationDefaults
        {
            HairStyles = defaults.HairStyles,
            BodyType = defaults.BodyType,
            ClassCode = defaults.ClassCode,
            Eye = defaults.Eye,
            HairStyle = defaults.HairStyle,
            Mustache = defaults.Mustache,
            Cloak = defaults.Cloak,
            Pants = defaults.Pants,
            Dress = defaults.Dress,
            Armor = defaults.Armor,
            Helmet = defaults.Helmet,
        });
    }
}
