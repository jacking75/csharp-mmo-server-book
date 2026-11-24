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

    /// <summary>쓰기 트랜잭션 안에서 현재 격리 수준을 돌려주는 질의. SQLite처럼 따로 물을 수 없으면 null이다.</summary>
    protected virtual string? IsolationLevelSql => null;

    public async Task VerifyWriteIsolationAsync(DbConnection connection, CancellationToken cancellationToken = default)
    {
        if (IsolationLevelSql is null)
        {
            return;
        }

        await using var transaction = await BeginWriteTransactionAsync(connection, cancellationToken);
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = IsolationLevelSql;

        var scalar = await command.ExecuteScalarAsync(cancellationToken);
        var level = Convert.ToString(scalar, System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty;
        await transaction.RollbackAsync(cancellationToken);

        if (!level.Trim().Equals("serializable", StringComparison.OrdinalIgnoreCase))
        {
            throw new WriteIsolationException(
                $"{Provider} 쓰기 트랜잭션의 격리 수준이 '{level}'이다. 보상·거래·장비 변경은 Serializable에 기대므로 서버를 시작하지 않는다.");
        }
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
