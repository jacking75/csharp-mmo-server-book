using System;
using System.Threading.Tasks;
using LoginServer.Application.Ports;
using LoginServer.Domain;
using Microsoft.Extensions.Logging;

namespace LoginServer.Application.Services;

/// <summary>
/// 라이브 운영 도구의 유스케이스. 점검·공지·GM 명령·제재가 전부 여기를 지난다.
///
/// 모든 행위가 <see cref="IOpsAuditLog"/>에 한 줄을 남긴다. 실패한 시도도 남긴다 —
/// "왜 안 됐냐"는 문의에 답하려면 성공만큼 실패가 중요하다.
///
/// 유스케이스는 책임별 partial 파일에 나눠 두고, 이 파일에는 모두가 함께 쓰는 감사 기록만 둔다.
/// </summary>
public partial class OpsService
{
    private readonly IOpsStore _ops;
    private readonly IAccountSanctionRepository _sanctions;
    private readonly IOpsAuditLog _audit;
    private readonly IGmClient _gm;
    private readonly IAnomalyReview _anomalies;
    private readonly IGameEventLookup _gameEvents;
    private readonly ILogger<OpsService> _logger;

    public OpsService(IOpsStore ops, IAccountSanctionRepository sanctions, IOpsAuditLog audit, IGmClient gm,
        IAnomalyReview anomalies, IGameEventLookup gameEvents, ILogger<OpsService> logger)
    {
        _ops = ops;
        _sanctions = sanctions;
        _audit = audit;
        _gm = gm;
        _anomalies = anomalies;
        _gameEvents = gameEvents;
        _logger = logger;
    }

    /// <summary>검증에서 거절한 요청도 남긴다. "누가 무엇을 시도했나"는 성공한 것만으로는 답할 수 없다.</summary>
    private Task<OpsResult> RejectedAsync(String actor, String action, Int64 accountId = 0, Int64 characterId = 0)
        => AuditAsync(actor, action, String.Empty, "rejected: invalid request", OpsResult.InvalidRequest, accountId, characterId);

    /// <summary>
    /// 인증에 실패한 호출. 행위자 헤더는 인증되지 않은 주장이므로 감사의 행위자 칸에는 쓰지 않고 상세에만 적는다.
    /// 응답 코드는 호출자가 정한다(401) - 여기서는 기록만 한다.
    /// </summary>
    public Task AuditDeniedAsync(String claimedActor, String method, String path, String remoteAddress)
    {
        var detail = $"claimed={claimedActor} {method} {path} from={remoteAddress}";
        var truncated = detail.Length > 250 ? detail[..250] : detail;

        return AuditAsync("(unauthenticated)", "auth-denied", String.Empty, truncated, OpsResult.Unauthorized);
    }

    /// <summary>상태를 바꾸지 않는 조회도 누가 봤는지 남긴다.</summary>
    public Task AuditReadAsync(String actor, String action, String detail)
        => AuditAsync(actor, action, String.Empty, detail, OpsResult.Ok);

    private async Task<OpsResult> AuditAsync(String actor, String action, String reason, String detail, OpsResult result,
        Int64 accountId = 0, Int64 characterId = 0)
    {
        var written = await _audit.WriteAsync(new OpsAuditEntry
        {
            OccurredAtUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            Actor = actor,
            Action = action,
            TargetAccountId = accountId,
            TargetCharacterId = characterId,
            Reason = reason,
            Detail = detail,
            Result = result.ToString(),
        });

        if (!written)
        {
            // 명령은 이미 나갔다. 감사 줄만 없는 상태이므로 운영자가 알아야 한다 - 성공 응답으로 덮지 않는다.
            _logger.LogError("[Ops] Audit write failed. Actor={Actor} Action={Action} Result={Result}", actor, action, result);
            if (result == OpsResult.Ok)
            {
                result = OpsResult.AuditFailed;
            }
        }

        _logger.LogInformation(
            "[Ops] Actor={Actor} Action={Action} Account={AccountId} Character={CharacterId} Result={Result} Detail={Detail}",
            actor, action, accountId, characterId, result, detail);
        return result;
    }
}
