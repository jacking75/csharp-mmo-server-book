using System;
using System.Threading.Tasks;
using LoginServer.Api.Dto;
using LoginServer.Application.Services;
using LoginServer.Domain;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using SharedProtocol;

namespace LoginServer.Api.Controllers;

/// <summary>
/// 라이브 운영 API(O05). 사내 도구만 부르는 경로라 게임 클라이언트의 인증(AuthToken)이 아니라
/// 운영 키 헤더로 막는다. 웹 관리자 UI는 만들지 않는다 — 이 API가 경계다.
///
/// 행위자(<c>X-Ops-Actor</c>)를 요구하는 이유는 감사 로그의 첫 칸이 "누가"이기 때문이다.
/// 키만으로 호출할 수 있게 두면 감사 로그가 전부 같은 이름으로 남아 쓸모가 없어진다.
/// </summary>
[ApiController]
[Route("ops")]
public class OpsController : ControllerBase
{
    private const string KeyHeader = "X-Ops-Key";
    private const string ActorHeader = "X-Ops-Actor";

    private readonly OpsService _service;
    private readonly string _apiKey;

    public OpsController(OpsService service, IConfiguration configuration)
    {
        _service = service;
        _apiKey = configuration["Ops:ApiKey"] ?? String.Empty;
    }

    [HttpGet("maintenance")]
    public async Task<IActionResult> GetMaintenance()
    {
        if (!TryAuthorize(out _)) return Unauthorized();
        var state = await _service.GetMaintenanceAsync();
        return Ok(new OpsMaintenanceResponse { Enabled = state.Enabled, Message = state.Message, AllowedAccountIds = state.AllowedAccountIds });
    }

    [HttpPost("maintenance")]
    public async Task<IActionResult> SetMaintenance(OpsMaintenanceRequest request)
    {
        if (!TryAuthorize(out var actor)) return Unauthorized();
        var result = await _service.SetMaintenanceAsync(actor, new MaintenanceState
        {
            Enabled = request.Enabled,
            Message = request.Message,
            AllowedAccountIds = request.AllowedAccountIds,
        }, request.Reason);
        return Ok(new OpsResponse { Result = result });
    }

    [HttpPost("notice")]
    public async Task<IActionResult> Notice(OpsNoticeRequest request)
    {
        if (!TryAuthorize(out var actor)) return Unauthorized();
        return Ok(new OpsResponse { Result = await _service.NoticeAsync(actor, request.WorldId, request.Message) });
    }

    [HttpPost("kick")]
    public async Task<IActionResult> Kick(OpsKickRequest request)
    {
        if (!TryAuthorize(out var actor)) return Unauthorized();
        return Ok(new OpsResponse { Result = await _service.KickAsync(actor, request.AccountId, request.Reason) });
    }

    [HttpPost("ban")]
    public async Task<IActionResult> Ban(OpsBanRequest request)
    {
        if (!TryAuthorize(out var actor)) return Unauthorized();
        return Ok(new OpsResponse { Result = await _service.BanAsync(actor, request.AccountId, request.Minutes, request.Reason) });
    }

    [HttpPost("unban")]
    public async Task<IActionResult> Unban(OpsKickRequest request)
    {
        if (!TryAuthorize(out var actor)) return Unauthorized();
        return Ok(new OpsResponse { Result = await _service.UnbanAsync(actor, request.AccountId, request.Reason) });
    }

    [HttpPost("teleport")]
    public async Task<IActionResult> Teleport(OpsTeleportRequest request)
    {
        if (!TryAuthorize(out var actor)) return Unauthorized();
        return Ok(new OpsResponse
        {
            Result = await _service.TeleportAsync(actor, request.WorldId, request.CharacterId, request.MapId, request.X, request.Y, request.Reason)
        });
    }

    [HttpPost("item")]
    public async Task<IActionResult> GrantItem(OpsItemGrantRequest request)
    {
        if (!TryAuthorize(out var actor)) return Unauthorized();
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
        if (!TryAuthorize(out var actor)) return Unauthorized();
        var (result, character) = await _service.CharacterAsync(actor, worldId, characterId);
        if (result != OpsResult.Ok || character is null) return Ok(new OpsCharacterResponse { Result = result });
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

    [HttpGet("account")]
    public async Task<IActionResult> Account([FromQuery] Int64 accountId)
    {
        if (!TryAuthorize(out _)) return Unauthorized();
        var sanction = await _service.FindSanctionAsync(accountId);
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        return Ok(new OpsAccountResponse
        {
            Result = OpsResult.Ok,
            AccountId = accountId,
            Banned = sanction is not null && sanction.IsActive(now),
            Reason = sanction?.Reason ?? String.Empty,
            IssuedBy = sanction?.IssuedBy ?? String.Empty,
            IssuedAtUnixMs = sanction?.IssuedAtUnixMs ?? 0,
            EndsAtUnixMs = sanction?.EndsAtUnixMs ?? 0,
        });
    }

    // 키 비교는 상수 시간으로 한다. 어디까지 맞았는지가 응답 시간으로 새어 나가지 않게(S02와 같은 이유).
    private bool TryAuthorize(out String actor)
    {
        actor = Request.Headers.TryGetValue(ActorHeader, out var value) ? value.ToString() : String.Empty;
        if (String.IsNullOrWhiteSpace(_apiKey) || String.IsNullOrWhiteSpace(actor) || actor.Length > 64) return false;
        return Request.Headers.TryGetValue(KeyHeader, out var key) && InternalSecurity.KeyMatches(key.ToString(), _apiKey);
    }
}
