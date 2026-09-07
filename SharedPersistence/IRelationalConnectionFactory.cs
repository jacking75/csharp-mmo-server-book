using System.Data.Common;
using SqlKata.Execution;

namespace SharedPersistence;

public interface IRelationalConnectionFactory
{
    Task<DbConnection> OpenAsync(string logicalName, CancellationToken cancellationToken = default);
    QueryFactory CreateQueryFactory(DbConnection connection);
}
