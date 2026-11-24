using System.Threading.Tasks;
using LoginServer.Api.Dto;
using LoginServer.Application.Services;
using Microsoft.AspNetCore.Mvc;
using SharedProtocol;

namespace LoginServer.Api.Controllers;

// 치팅 관찰 기록: 목록과 검토.
public partial class OpsController
{
    /// <summary>
    /// 검토를 기다리는 치팅 관찰 기록. 여기까지가 "관찰"이고, 판단은 사람이 한다.
    /// </summary>
    [HttpGet("anomaly")]
    public async Task<IActionResult> ListAnomalies([FromQuery] string status = "pending", [FromQuery] int limit = 50)
    {
        if (!TryAuthorize(out var actor))
        {
            return await DenyAsync();
        }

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
        if (!TryAuthorize(out var actor))
        {
            return await DenyAsync();
        }

        return Ok(new OpsResponse { Result = await _service.AnomalyReviewAsync(actor, request) });
    }
}
