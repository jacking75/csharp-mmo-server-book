using System.Data.Common;

namespace SharedPersistence;

public interface IDatabaseDialect
{
    DatabaseProvider Provider { get; }
    Task<DbTransaction> BeginWriteTransactionAsync(DbConnection connection, CancellationToken cancellationToken = default);
    Task<long> GetDatabaseUnixMillisecondsAsync(DbConnection connection, DbTransaction? transaction = null,
        CancellationToken cancellationToken = default);
    DatabaseErrorKind Classify(Exception exception);
}
