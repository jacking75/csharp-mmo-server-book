using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using LoginServer.Application.Ports;
using SharedPersistence;
using SharedProtocol;
using SqlKata.Execution;

namespace LoginServer.Infrastructure.Ops;

/// <summary>
/// 치팅 관찰 기록을 읽고, 사람이 내린 결정을 적는다.
///
/// 감사 로그(<see cref="OpsAuditRepository"/>)와 같은 Log DB 를 본다. 쓰는 쪽은 게임 서버(DBWorker)이고
/// 읽고 판정하는 쪽은 운영 API 다 — 자료의 주인이 둘로 갈린 것이 아니라, 관찰과 결정을 나눈 것이다.
/// </summary>
public sealed class AnomalyReviewRepository(IRelationalConnectionFactory connections, IDatabaseDialect dialect) : IAnomalyReview
{
    public async Task<IReadOnlyList<AnomalyReportEntry>> ListAsync(string status, int limit)
    {
        await using var connection = await connections.OpenAsync("Log");
        using var db = connections.CreateQueryFactory(connection);
        var query = db.Query("AnomalyReport").OrderByDesc("LastSeenAtUnixMs").Limit(Math.Clamp(limit, 1, 200));
        if (!string.IsNullOrWhiteSpace(status))
        {
            query = query.Where("Status", status);
        }

        return [.. (await query.GetAsync<AnomalyReportEntry>())];
    }

    public async Task<AnomalyReportEntry> FindAsync(long reportId)
    {
        await using var connection = await connections.OpenAsync("Log");
        using var db = connections.CreateQueryFactory(connection);
        return (await db.Query("AnomalyReport").Where("ReportId", reportId).GetAsync<AnomalyReportEntry>()).FirstOrDefault();
    }

    public async Task<bool> ReviewAsync(long reportId, string status, string reviewedBy, string note)
    {
        using var writeLease = await DatabaseWriteGate.EnterAsync(dialect.Provider);
        await using var connection = await connections.OpenAsync("Log");
        using var db = connections.CreateQueryFactory(connection);
        var updated = await db.Query("AnomalyReport").Where("ReportId", reportId).UpdateAsync(new
        {
            Status = status,
            ReviewedBy = reviewedBy,
            ReviewedAtUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            ReviewNote = note,
        });

        return updated > 0;
    }
}
