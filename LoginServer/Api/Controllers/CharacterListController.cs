using System.Threading.Tasks;
using LoginServer.Api.Dto;
using LoginServer.Application.Services;
using LoginServer.Domain;
using Microsoft.AspNetCore.Mvc;

namespace LoginServer.Api.Controllers;

[ApiController]
[Route("[controller]")]
public class CharacterListController : ControllerBase
{
    private readonly CharacterListService _service;

    public CharacterListController(CharacterListService service)
    {
        _service = service;
    }

    [HttpPost]
    public async Task<PkCharacterListRes> Post(PkCharacterListReq request)
    {
        var userInfo = (UserInfo)HttpContext.Items[nameof(UserInfo)];
        var result = await _service.GetAsync(request.WorldId, userInfo.AccountId);

        var response = new PkCharacterListRes { Result = result.Result };
        if (result.Result != ErrorCode.None)
        {
            return response;
        }

        foreach (var character in result.Characters)
        {
            response.CharacterInfoList.Add(new CharacterInfo
            {
                CharacterId = character.CharacterId,
                Level = character.Level,
                NickName = character.Nickname,
                BodyType = character.BodyType,
                ClassCode = character.ClassCode,
            });
        }

        foreach (var look in result.Looks)
        {
            response.CharacterLookList.Add(new CharacterLookInfo
            {
                CharacterId = look.CharacterId,
                Eye = look.Eye,
                HairStyle = look.HairStyle,
                Mustache = look.Mustache,
                Cloak = look.Cloak,
                Pants = look.Pants,
                Dress = look.Dress,
                Armor = look.Armor,
                Helmet = look.Helmet
            });
        }

        return response;
    }
}
