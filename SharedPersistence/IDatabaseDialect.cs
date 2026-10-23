using System.Data.Common;

namespace SharedPersistence;

public interface IDatabaseDialect
{
    DatabaseProvider Provider { get; }
    string QuoteIdentifier(string identifier);
    Task<DbTransaction> BeginWriteTransactionAsync(DbConnection connection, CancellationToken cancellationToken = default);

    /// <summary>
    /// 쓰기 트랜잭션이 실제로 Serializable로 도는지 DB에 물어 확인한다. 아니면 <see cref="InvalidOperationException"/>이다.
    /// 읽고-계산하고-쓰는 경로들이 이 격리 수준에 기대므로, 서버·접속 설정이 낮추면 시작 때 거부해야 한다.
    /// </summary>
    Task VerifyWriteIsolationAsync(DbConnection connection, CancellationToken cancellationToken = default);
    Task<long> GetDatabaseUnixMillisecondsAsync(DbConnection connection, DbTransaction? transaction = null,
        CancellationToken cancellationToken = default);
    DatabaseErrorKind Classify(Exception exception);
}
