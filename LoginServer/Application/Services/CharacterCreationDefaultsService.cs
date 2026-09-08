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
        var response = await _characters.DefaultsAsync(1);
        var error = CharacterServiceErrorMapper.ToLoginError(response.Result, response.CharacterErrorCode);
        var defaults = response.Data;
        return error == ErrorCode.None
            ? (error, new CharacterCreationDefaults { BodyType = defaults.BodyType, ClassCode = defaults.ClassCode, Eye = defaults.Eye, HairStyle = defaults.HairStyle, Mustache = defaults.Mustache, Cloak = defaults.Cloak, Pants = defaults.Pants, Dress = defaults.Dress, Armor = defaults.Armor, Helmet = defaults.Helmet })
            : (error == ErrorCode.CharacterServiceUnavailable ? ErrorCode.CharacterCreationDefaultsUnavailable : error, null);
    }
}
