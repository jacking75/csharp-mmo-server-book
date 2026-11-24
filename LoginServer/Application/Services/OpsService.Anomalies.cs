using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using SharedProtocol;

namespace LoginServer.Application.Services;

// 치팅 관찰 기록: 목록과 검토.
public partial class OpsService
{
    /// <summary>검토를 기다리는 관찰 기록. 기본은 아직 아무도 보지 않은 것들이다.</summary>
    public Task<IReadOnlyList<AnomalyReportEntry>> AnomalyListAsync(String status, Int32 limit)
        => _anomalies.ListAsync(String.IsNullOrWhiteSpace(status) ? "pending" : status, limit <= 0 ? 50 : limit);

    /// <summary>
    /// 관찰 기록 하나를 검토한다. <b>제재는 여기서만 일어난다</b> —
    /// 탐지는 여전히 아무것도 막지 않고, 사람이 이 호출을 해야 계정이 정지된다.
    ///
    /// 제재를 고르면 계정 정지(<see cref="BanAsync"/>)와 같은 길을 탄다. 따로 만들지 않는 이유는
    /// 제재의 결과가 한 곳에만 남아야 나중에 "왜 막혔나"를 한 번에 볼 수 있기 때문이다.
    /// </summary>
    public async Task<OpsResult> AnomalyReviewAsync(String actor, AnomalyReviewRequest request)
    {
        var isSanction = String.Equals(request.Decision, AnomalyReviewDecision.Sanction, StringComparison.Ordinal);
        if (IsInvalidReview(request, isSanction))
        {
            return await RejectedAsync(actor, "anomaly-review");
        }

        var report = await _anomalies.FindAsync(request.ReportId);
        if (report is null)
        {
            return OpsResult.NotFound;
        }

        var note = request.Note ?? String.Empty;
        var status = isSanction ? "sanctioned" : "dismissed";
        if (!await _anomalies.ReviewAsync(request.ReportId, status, actor, note))
        {
            return OpsResult.NotFound;
        }

        if (isSanction)
        {
            // 제재의 사유에는 어떤 신호를 보고 내린 결정인지를 남긴다. 나중에 임계값을 다시 정할 때의 재료다.
            var reason = String.IsNullOrWhiteSpace(note) ? $"anomaly:{report.Kind}" : $"anomaly:{report.Kind} {note}";
            await BanAsync(actor, report.AccountId, request.BanMinutes!.Value, reason);
        }

        return await AuditAsync(actor, "anomaly-review", note,
            $"report={request.ReportId} kind={report.Kind} occurrences={report.Occurrences}"
            + $" decision={status} banMinutes={request.BanMinutes}",
            OpsResult.Ok, report.AccountId, report.CharacterId);
    }

    // 제재는 정지 기간을 명시해야 한다. 기간을 빠뜨린 요청이 무기한 정지가 되지 않게 한다.
    private static bool IsInvalidReview(AnomalyReviewRequest request, bool isSanction)
        => request.ReportId <= 0 || (request.Note?.Length ?? 0) > 200
            || (isSanction && request.BanMinutes is null or < 0)
            || (!isSanction && !String.Equals(request.Decision, AnomalyReviewDecision.Dismiss, StringComparison.Ordinal));
}
