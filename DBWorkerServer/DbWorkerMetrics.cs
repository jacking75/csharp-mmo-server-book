using System.Diagnostics;
using System.Diagnostics.Metrics;

using SharedPersistence;

namespace DBWorkerServer;

// DBWorker의 게임 지표.
// 엔드포인트별 요청율·지연은 ASP.NET Core 기본 계측(http.server.request.duration)이 http.route 라벨로 이미 준다.
// 여기서는 그것으로 알 수 없는 것 — 리미터 거절, 트랜잭션 재시도, DB 오류 종류 — 만 센다.
public sealed class DbWorkerMetrics
{
    public const string MeterName = "MMORPG.DBWorker";

    private readonly Meter _meter = new(MeterName);
    private readonly Counter<long> _limiterRejected;
    private readonly Counter<long> _transactionRetries;
    private readonly Counter<long> _databaseErrors;

    public DbWorkerMetrics()
    {
        _limiterRejected = _meter.CreateCounter<long>("dbworker.limiter.rejected", "{request}",
            "동시성 리미터가 자리를 내주지 못해 거절한 요청 수.");
        _transactionRetries = _meter.CreateCounter<long>("dbworker.transaction.retries", "{attempt}",
            "DB 실패로 트랜잭션을 다시 시도한 횟수.");
        _databaseErrors = _meter.CreateCounter<long>("dbworker.database.errors", "{error}",
            "분류된 DB 예외 수. 데드락 수는 kind=\"Deadlock\"으로 본다.");
    }

    public void LimiterRejected() => _limiterRejected.Add(1);

    public void TransactionRetried(string repository)
        => _transactionRetries.Add(1, new TagList { { "repository", repository } });

    public void DatabaseError(string repository, DatabaseErrorKind kind)
        => _databaseErrors.Add(1, new TagList { { "repository", repository }, { "kind", kind.ToString() } });
}
