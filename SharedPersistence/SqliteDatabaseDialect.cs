using System.Data.Common;
using Microsoft.Data.Sqlite;

namespace SharedPersistence;

public sealed class SqliteDatabaseDialect : DatabaseDialect
{
    public override DatabaseProvider Provider => DatabaseProvider.Sqlite;
    protected override char IdentifierQuote => '"';

    protected override string CurrentUnixMillisecondsSql => "SELECT CAST(unixepoch('subsec') * 1000 AS INTEGER);";

    public override Task<DbTransaction> BeginWriteTransactionAsync(DbConnection connection,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (connection is not SqliteConnection sqliteConnection)
        {
            throw new ArgumentException("Sqlite 연결이 필요하다.", nameof(connection));
        }

        return Task.FromResult<DbTransaction>(sqliteConnection.BeginTransaction(deferred: false));
    }

    public override DatabaseErrorKind Classify(Exception exception)
    {
        if (exception is not SqliteException sqliteException)
        {
            return DatabaseErrorKind.Other;
        }

        // 제약 위반은 확장 코드라야 종류를 구분할 수 있고(SQLITE_CONSTRAINT_*), 잠금 경합은 기본 코드로 온다.
        return sqliteException.SqliteExtendedErrorCode switch
        {
            787 => DatabaseErrorKind.ForeignKeyViolation,
            1555 or 2067 => DatabaseErrorKind.DuplicateKey,
            _ => sqliteException.SqliteErrorCode is 5 or 6 ? DatabaseErrorKind.Busy : DatabaseErrorKind.Other
        };
    }
}
