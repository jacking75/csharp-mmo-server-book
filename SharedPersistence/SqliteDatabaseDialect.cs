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

        return sqliteException.SqliteExtendedErrorCode switch
        {
            787 => DatabaseErrorKind.ForeignKeyViolation,
            5 or 6 => DatabaseErrorKind.Busy,
            19 => DatabaseErrorKind.DuplicateKey,
            _ => DatabaseErrorKind.Other
        };
    }
}
