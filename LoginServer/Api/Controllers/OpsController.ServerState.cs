using System;
using System.Linq;
using System.Threading.Tasks;
using LoginServer.Api.Dto;
using LoginServer.Application.Services;
using LoginServer.Domain;
using LoginServer.Infrastructure.Discovery;
using Microsoft.AspNetCore.Mvc;

namespace LoginServer.Api.Controllers;

// 서버 상태: 점검·공지·증설 판단.
public partial class OpsController
{
    [HttpGet("maintenance")]
    public async Task<IActionResult> GetMaintenance()
    {
        if (!TryAuthorize(out var actor))
        {
            return await DenyAsync();
        }

        await _service.AuditReadAsync(actor, "maintenance-read", String.Empty);
        var state = await _service.GetMaintenanceAsync();

        return Ok(new OpsMaintenanceResponse
        {
            Enabled = state.Enabled,
            Message = state.Message,
            AllowedAccountIds = state.AllowedAccountIds,
        });
    }

    [HttpPost("maintenance")]
    public async Task<IActionResult> SetMaintenance(OpsMaintenanceRequest request)
    {
        if (!TryAuthorize(out var actor))
        {
            return await DenyAsync();
        }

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
        if (!TryAuthorize(out var actor))
        {
            return await DenyAsync();
        }

        return Ok(new OpsResponse { Result = await _service.NoticeAsync(actor, request.WorldId, request.Message) });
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
        if (!TryAuthorize(out var actor))
        {
            return await DenyAsync();
        }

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
}
