using System;
using System.Threading.Tasks;
using LoginServer.Api.Dto;
using LoginServer.Application.Services;
using Microsoft.AspNetCore.Mvc;

namespace LoginServer.Api.Controllers;

// 계정: 강제 종료·정지·정지 해제·제재 조회.
public partial class OpsController
{
    [HttpPost("kick")]
    public async Task<IActionResult> Kick(OpsKickRequest request)
    {
        if (!TryAuthorize(out var actor))
        {
            return await DenyAsync();
        }

        return Ok(new OpsResponse { Result = await _service.KickAsync(actor, request.AccountId, request.Reason) });
    }

    [HttpPost("ban")]
    public async Task<IActionResult> Ban(OpsBanRequest request)
    {
        if (!TryAuthorize(out var actor))
        {
            return await DenyAsync();
        }

        return Ok(new OpsResponse { Result = await _service.BanAsync(actor, request.AccountId, request.Minutes ?? -1, request.Reason) });
    }

    [HttpPost("unban")]
    public async Task<IActionResult> Unban(OpsKickRequest request)
    {
        if (!TryAuthorize(out var actor))
        {
            return await DenyAsync();
        }

        return Ok(new OpsResponse { Result = await _service.UnbanAsync(actor, request.AccountId, request.Reason) });
    }

    [HttpGet("account")]
    public async Task<IActionResult> Account([FromQuery] Int64 accountId)
    {
        if (!TryAuthorize(out var actor))
        {
            return await DenyAsync();
        }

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
}
