using System.Data;
using System.Data.Common;

namespace SharedPersistence;

public abstract class DatabaseDialect : IDatabaseDialect
{
    public abstract DatabaseProvider Provider { get; }

    public virtual Task<DbTransaction> BeginWriteTransactionAsync(DbConnection connection,
        CancellationToken cancellationToken = default)
    {
        return connection.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken).AsTask();
    }

    public async Task<long> GetDatabaseUnixMillisecondsAsync(DbConnection connection, DbTransaction? transaction = null,
        CancellationToken cancellationToken = default)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = CurrentUnixMillisecondsSql;
        command.Transaction = transaction;
        var value = await command.ExecuteScalarAsync(cancellationToken);
        return Convert.ToInt64(value, System.Globalization.CultureInfo.InvariantCulture);
    }

    protected abstract string CurrentUnixMillisecondsSql { get; }

    public abstract DatabaseErrorKind Classify(Exception exception);
}
