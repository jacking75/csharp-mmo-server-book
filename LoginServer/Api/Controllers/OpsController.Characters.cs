using System;
using System.Threading.Tasks;
using LoginServer.Api.Dto;
using LoginServer.Application.Services;
using Microsoft.AspNetCore.Mvc;
using SharedProtocol;

namespace LoginServer.Api.Controllers;

// 캐릭터·아이템 GM 명령: 텔레포트·지급·조회·복구·이관.
public partial class OpsController
{
    [HttpPost("teleport")]
    public async Task<IActionResult> Teleport(OpsTeleportRequest request)
    {
        if (!TryAuthorize(out var actor))
        {
            return await DenyAsync();
        }

        return Ok(new OpsResponse
        {
            Result = await _service.TeleportAsync(
                actor, request.WorldId, request.CharacterId, request.MapId, request.X, request.Y, request.Reason)
        });
    }

    [HttpPost("item")]
    public async Task<IActionResult> GrantItem(OpsItemGrantRequest request)
    {
        if (!TryAuthorize(out var actor))
        {
            return await DenyAsync();
        }

        var result = await _service.GrantItemAsync(actor, new GmItemGrantRequest
        {
            WorldId = request.WorldId,
            RequestId = request.RequestId,
            CharacterId = request.CharacterId,
            ItemCode = request.ItemCode,
            Quantity = request.Quantity,
            Reason = request.Reason,
        }, request.Reason);

        return Ok(new OpsResponse { Result = result });
    }

    [HttpGet("character")]
    public async Task<IActionResult> Character([FromQuery] Int32 worldId, [FromQuery] Int64 characterId)
    {
        if (!TryAuthorize(out var actor))
        {
            return await DenyAsync();
        }

        var (result, character) = await _service.CharacterAsync(actor, worldId, characterId);
        if (result != OpsResult.Ok || character is null)
        {
            return Ok(new OpsCharacterResponse { Result = result });
        }

        return Ok(new OpsCharacterResponse
        {
            Result = OpsResult.Ok,
            CharacterId = character.CharacterId,
            AccountId = character.AccountId,
            Nickname = character.Nickname,
            Level = character.Level,
            Exp = character.Exp,
            Gold = character.Gold,
            MapId = character.MapId,
            PositionX = character.PositionX,
            PositionY = character.PositionY,
            Hp = character.Hp,
            Online = !String.IsNullOrEmpty(character.OwnerId),
            ItemCount = character.ItemCount,
        });
    }

    /// <summary>
    /// 잃은 아이템을 되돌려 준다. 게임 로그의 "잃음" 한 줄이 근거다.
    /// </summary>
    [HttpPost("item/restore")]
    public async Task<IActionResult> RestoreItem(OpsItemRestoreRequest request)
    {
        if (!TryAuthorize(out var actor))
        {
            return await DenyAsync();
        }

        var result = await _service.RestoreItemAsync(actor, new OpsItemRestore
        {
            WorldId = request.WorldId,
            CharacterId = request.CharacterId,
            EventId = request.EventId,
            RequestId = request.RequestId,
        }, request.Reason);

        return Ok(new OpsResponse { Result = result });
    }

    /// <summary>
    /// 캐릭터를 다른 계정으로 옮긴다. 접속 중이면 거절된다.
    /// </summary>
    [HttpPost("character/transfer")]
    public async Task<IActionResult> TransferCharacter(OpsCharacterTransferRequest request)
    {
        if (!TryAuthorize(out var actor))
        {
            return await DenyAsync();
        }

        var result = await _service.TransferCharacterAsync(actor, new GmCharacterTransferRequest
        {
            WorldId = request.WorldId,
            RequestId = request.RequestId,
            CharacterId = request.CharacterId,
            TargetAccountId = request.TargetAccountId,
            Reason = request.Reason,
        }, request.Reason);

        return Ok(new OpsResponse { Result = result });
    }
}
