using System.Threading.Tasks;
using LoginServer.Api.Dto;
using LoginServer.Application.Services;
using LoginServer.Domain;
using Microsoft.AspNetCore.Mvc;

namespace LoginServer.Api.Controllers;

[ApiController]
[Route("[controller]")]
public sealed class CharacterCreationDefaultsController : ControllerBase
{
    private readonly CharacterCreationDefaultsService _service;

    public CharacterCreationDefaultsController(CharacterCreationDefaultsService service)
    {
        _service = service;
    }

    [HttpPost]
    public async Task<PkCharacterCreationDefaultsRes> Post(PkCharacterCreationDefaultsReq request)
    {
        var (errorCode, defaults) = await _service.GetAsync();
        if (errorCode != ErrorCode.None)
        {
            return new PkCharacterCreationDefaultsRes { Result = errorCode };
        }

        return new PkCharacterCreationDefaultsRes
        {
            Result = ErrorCode.None,
            Defaults = new CharacterCreationDefaultsDto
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
            }
        };
    }
}
