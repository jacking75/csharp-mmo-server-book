using System.Data;
using System.Data.Common;

namespace SharedPersistence;

public abstract class DatabaseDialect : IDatabaseDialect
{
    public abstract DatabaseProvider Provider { get; }
    protected abstract char IdentifierQuote { get; }

    public string QuoteIdentifier(string identifier)
    {
        if (string.IsNullOrWhiteSpace(identifier)
            || identifier.Any(character => !(char.IsLetterOrDigit(character) || character == '_')))
        {
            throw new ArgumentException("유효한 DB 식별자가 필요하다.", nameof(identifier));
        }

        return $"{IdentifierQuote}{identifier}{IdentifierQuote}";
    }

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
