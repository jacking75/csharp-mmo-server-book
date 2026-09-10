using System.Data.Common;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Options;
using MySqlConnector;
using Npgsql;
using SqlKata.Compilers;
using SqlKata.Execution;

namespace SharedPersistence;

public sealed class RelationalConnectionFactory : IRelationalConnectionFactory
{
    private readonly RelationalDatabaseOptions _options;
    private readonly Compiler _compiler;

    public RelationalConnectionFactory(IOptions<RelationalDatabaseOptions> options)
    {
        _options = options.Value;
        _compiler = _options.GetProvider() switch
        {
            DatabaseProvider.Sqlite => new SqliteCompiler(),
            DatabaseProvider.MySql => new MySqlCompiler(),
            DatabaseProvider.PostgreSql => new PostgresCompiler(),
            _ => throw new InvalidOperationException("지원하지 않는 관계형 DB Provider다.")
        };
    }

    public Task<DbConnection> OpenAsync(string logicalName, CancellationToken cancellationToken = default)
        => OpenConnectionAsync(_options.GetConnectionString(logicalName), cancellationToken);

    public Task<DbConnection> OpenReadAsync(string logicalName, CancellationToken cancellationToken = default)
        => OpenConnectionAsync(_options.GetReadConnectionString(logicalName), cancellationToken);

    private async Task<DbConnection> OpenConnectionAsync(string connectionString, CancellationToken cancellationToken)
    {
        var connection = CreateConnection(connectionString);
        try
        {
            await connection.OpenAsync(cancellationToken);
            return connection;
        }
        catch
        {
            await connection.DisposeAsync();
            throw;
        }
    }

    public QueryFactory CreateQueryFactory(DbConnection connection)
    {
        return new QueryFactory(connection, _compiler);
    }

    private DbConnection CreateConnection(string connectionString)
    {
        return _options.GetProvider() switch
        {
            DatabaseProvider.Sqlite => new SqliteConnection(connectionString),
            DatabaseProvider.MySql => new MySqlConnection(connectionString),
            DatabaseProvider.PostgreSql => new NpgsqlConnection(connectionString),
            _ => throw new InvalidOperationException("지원하지 않는 관계형 DB Provider다.")
        };
    }
}
