using MySqlConnector;

namespace SharedPersistence;

public sealed class MySqlDatabaseDialect : DatabaseDialect
{
    public override DatabaseProvider Provider => DatabaseProvider.MySql;
    protected override char IdentifierQuote => '`';

    protected override string CurrentUnixMillisecondsSql =>
        "SELECT CAST(UNIX_TIMESTAMP(CURRENT_TIMESTAMP(3)) * 1000 AS SIGNED);";

    protected override string? IsolationLevelSql => "SELECT @@transaction_isolation;";

    public override DatabaseErrorKind Classify(Exception exception)
    {
        if (exception is not MySqlException mySqlException)
        {
            return DatabaseErrorKind.Other;
        }

        return mySqlException.Number switch
        {
            1062 => DatabaseErrorKind.DuplicateKey,
            1451 or 1452 => DatabaseErrorKind.ForeignKeyViolation,
            1205 => DatabaseErrorKind.Busy,
            1213 => DatabaseErrorKind.Deadlock,
            _ => DatabaseErrorKind.Other
        };
    }
}
