using System;
using System.Threading.Tasks;
using LoginServer.Api.Dto;
using System.Linq;
using LoginServer.Application;
using LoginServer.Application.Services;
using LoginServer.Infrastructure.Discovery;
using LoginServer.Domain;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using SharedProtocol;

namespace LoginServer.Api.Controllers;

/// <summary>
/// 라이브 운영 API. 사내 도구만 부르는 경로라 게임 클라이언트의 인증(AuthToken)이 아니라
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
    private readonly OpsKeys _keys;

    public OpsController(OpsService service, OpsKeys keys)
    {
        _service = service;
        _keys = keys;
    }

    [HttpGet("maintenance")]
    public async Task<IActionResult> GetMaintenance()
    {
        if (!TryAuthorize(out var actor)) return await DenyAsync();
        await _service.AuditReadAsync(actor, "maintenance-read", String.Empty);
        var state = await _service.GetMaintenanceAsync();
        return Ok(new OpsMaintenanceResponse { Enabled = state.Enabled, Message = state.Message, AllowedAccountIds = state.AllowedAccountIds });
    }

    [HttpPost("maintenance")]
    public async Task<IActionResult> SetMaintenance(OpsMaintenanceRequest request)
    {
        if (!TryAuthorize(out var actor)) return await DenyAsync();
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
        if (!TryAuthorize(out var actor)) return await DenyAsync();
        return Ok(new OpsResponse { Result = await _service.NoticeAsync(actor, request.WorldId, request.Message) });
    }

    [HttpPost("kick")]
    public async Task<IActionResult> Kick(OpsKickRequest request)
    {
        if (!TryAuthorize(out var actor)) return await DenyAsync();
        return Ok(new OpsResponse { Result = await _service.KickAsync(actor, request.AccountId, request.Reason) });
    }

    [HttpPost("ban")]
    public async Task<IActionResult> Ban(OpsBanRequest request)
    {
        if (!TryAuthorize(out var actor)) return await DenyAsync();
        return Ok(new OpsResponse { Result = await _service.BanAsync(actor, request.AccountId, request.Minutes ?? -1, request.Reason) });
    }

    [HttpPost("unban")]
    public async Task<IActionResult> Unban(OpsKickRequest request)
    {
        if (!TryAuthorize(out var actor)) return await DenyAsync();
        return Ok(new OpsResponse { Result = await _service.UnbanAsync(actor, request.AccountId, request.Reason) });
    }

    [HttpPost("teleport")]
    public async Task<IActionResult> Teleport(OpsTeleportRequest request)
    {
        if (!TryAuthorize(out var actor)) return await DenyAsync();
        return Ok(new OpsResponse
        {
            Result = await _service.TeleportAsync(actor, request.WorldId, request.CharacterId, request.MapId, request.X, request.Y, request.Reason)
        });
    }

    [HttpPost("item")]
    public async Task<IActionResult> GrantItem(OpsItemGrantRequest request)
    {
        if (!TryAuthorize(out var actor)) return await DenyAsync();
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
        if (!TryAuthorize(out var actor)) return await DenyAsync();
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
        if (!TryAuthorize(out var actor)) return await DenyAsync();
        await _service.AuditReadAsync(actor, "account-read", $"account={accountId}");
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

    /// <summary>
    /// 지금의 증설·축소 판단. 이 API 는 <b>판단만</b> 내놓는다 —
    /// 실제로 프로세스를 띄우고 내리는 것은 오케스트레이터(또는 tools/ops/Invoke-AutoScale.ps1)의 몫이다.
    ///
    /// 판단과 실행을 나눈 덕에 실행 쪽이 무엇이든 판단은 그대로 쓸 수 있고,
    /// 자동 실행을 켜기 전에 "이 판단이 맞는가"를 먼저 사람이 볼 수 있다.
    /// </summary>
    [HttpGet("scaling")]
    public async Task<IActionResult> GetScaling([FromServices] ScalingWatcher watcher)
    {
        if (!TryAuthorize(out var actor)) return await DenyAsync();
        await _service.AuditReadAsync(actor, "scaling-read", String.Empty);
        return Ok(new
        {
            result = OpsResult.Ok,
            worlds = watcher.Latest.Select(entry => new
            {
                worldId = entry.Key,
                decisions = entry.Value.Select(decision => new
                {
                    action = decision.Action.ToString(),
                    mapId = decision.MapId,
                    channelId = decision.ChannelId,
                    serviceId = decision.ServiceId,
                    reason = decision.Reason,
                }),
            }),
        });
    }

    /// <summary>
    /// 잃은 아이템을 되돌려 준다. 게임 로그의 "잃음" 한 줄이 근거다.
    /// </summary>
    [HttpPost("item/restore")]
    public async Task<IActionResult> RestoreItem(OpsItemRestoreRequest request)
    {
        if (!TryAuthorize(out var actor)) return await DenyAsync();
        var result = await _service.RestoreItemAsync(actor, new OpsItemRestore
        {
            WorldId = request.WorldId, CharacterId = request.CharacterId, EventId = request.EventId, RequestId = request.RequestId,
        }, request.Reason);
        return Ok(new OpsResponse { Result = result });
    }

    /// <summary>
    /// 캐릭터를 다른 계정으로 옮긴다. 접속 중이면 거절된다.
    /// </summary>
    [HttpPost("character/transfer")]
    public async Task<IActionResult> TransferCharacter(OpsCharacterTransferRequest request)
    {
        if (!TryAuthorize(out var actor)) return await DenyAsync();
        var result = await _service.TransferCharacterAsync(actor, new GmCharacterTransferRequest
        {
            WorldId = request.WorldId, RequestId = request.RequestId, CharacterId = request.CharacterId,
            TargetAccountId = request.TargetAccountId, Reason = request.Reason,
        }, request.Reason);
        return Ok(new OpsResponse { Result = result });
    }

    /// <summary>
    /// 검토를 기다리는 치팅 관찰 기록. 여기까지가 "관찰"이고, 판단은 사람이 한다.
    /// </summary>
    [HttpGet("anomaly")]
    public async Task<IActionResult> ListAnomalies([FromQuery] string status = "pending", [FromQuery] int limit = 50)
    {
        if (!TryAuthorize(out var actor)) return await DenyAsync();
        await _service.AuditReadAsync(actor, "anomaly-read", $"status={status} limit={limit}");
        return Ok(new { result = OpsResult.Ok, reports = await _service.AnomalyListAsync(status, limit) });
    }

    /// <summary>
    /// 관찰 기록 하나를 검토한다. 제재를 고르면 계정 정지까지 이어진다 —
    /// 탐지 자체는 여전히 아무것도 막지 않는다.
    /// </summary>
    [HttpPost("anomaly/review")]
    public async Task<IActionResult> ReviewAnomaly(AnomalyReviewRequest request)
    {
        if (!TryAuthorize(out var actor)) return await DenyAsync();
        return Ok(new OpsResponse { Result = await _service.AnomalyReviewAsync(actor, request) });
    }

    // 키 비교는 상수 시간으로 한다. 어디까지 맞았는지가 응답 시간으로 새어 나가지 않게(S02와 같은 이유).
    // 사람별 키로 들어오면 행위자는 키 주인으로 고정된다. 공용 키로 들어오면 요청 헤더의 이름을 쓴다(자기 신고).
    private bool TryAuthorize(out String actor)
    {
        actor = String.Empty;
        if (!Request.Headers.TryGetValue(KeyHeader, out var key)) return false;
        var identity = _keys.Authenticate(key.ToString());
        if (identity is null) return false;
        if (identity.Length > 0) { actor = identity; return true; }

        var claimed = ClaimedActor();
        if (String.IsNullOrWhiteSpace(claimed) || claimed.Length > OpsKeys.MaxActorLength) return false;
        actor = claimed;
        return true;
    }

    private String ClaimedActor() => Request.Headers.TryGetValue(ActorHeader, out var value) ? value.ToString() : String.Empty;

    /// <summary>인증 실패를 감사 로그에 남기고 401을 돌려준다. 응답 본문에는 이유를 싣지 않는다.</summary>
    private async Task<IActionResult> DenyAsync()
    {
        await _service.AuditDeniedAsync(ClaimedActor(), Request.Method, Request.Path.Value ?? String.Empty,
            HttpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown");
        return Unauthorized();
    }
}
