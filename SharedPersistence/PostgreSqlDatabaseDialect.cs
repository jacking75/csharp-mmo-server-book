using Npgsql;

namespace SharedPersistence;

public sealed class PostgreSqlDatabaseDialect : DatabaseDialect
{
    public override DatabaseProvider Provider => DatabaseProvider.PostgreSql;
    protected override char IdentifierQuote => '"';

    protected override string CurrentUnixMillisecondsSql =>
        "SELECT CAST(EXTRACT(EPOCH FROM clock_timestamp()) * 1000 AS BIGINT);";

    protected override string? IsolationLevelSql => "SHOW transaction_isolation;";

    public override DatabaseErrorKind Classify(Exception exception)
    {
        if (exception is not PostgresException postgresException)
        {
            return DatabaseErrorKind.Other;
        }

        return postgresException.SqlState switch
        {
            "23505" => DatabaseErrorKind.DuplicateKey,
            "23503" => DatabaseErrorKind.ForeignKeyViolation,
            "40001" => DatabaseErrorKind.SerializationFailure,
            "40P01" => DatabaseErrorKind.Deadlock,
            _ => DatabaseErrorKind.Other
        };
    }
}
