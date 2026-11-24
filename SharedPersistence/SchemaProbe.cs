namespace SharedPersistence;

/// <summary>
/// 접속만 되는 빈 DB 파일과 마이그레이션이 끝난 DB를 구분하는 readiness 검사의 재료다.
/// 접속 성공만 보면 표가 하나도 없는 DB도 "준비됨"이 되어, 첫 요청이 와서야 'no such table'로 터진다.
/// 서버가 실제로 쓰는 핵심 표 몇 개를 <c>SELECT 1 ... WHERE 1=0</c>으로 건드려 본다(행을 읽지 않아 비싸지 않다).
/// </summary>
public sealed class SchemaProbe(IRelationalConnectionFactory connections, IDatabaseDialect dialect)
{
    /// <summary>논리 DB(<paramref name="logicalName"/>)에 <paramref name="tables"/>가 모두 있으면 true. 접속이 안 되거나 하나라도 없으면 예외 또는 false다.</summary>
    public async Task<bool> TablesExistAsync(string logicalName, IEnumerable<string> tables, CancellationToken token)
    {
        await using var connection = await connections.OpenAsync(logicalName, token);

        foreach (var table in tables)
        {
            await using var command = connection.CreateCommand();
            command.CommandText = $"SELECT 1 FROM {dialect.QuoteIdentifier(table)} WHERE 1=0";

            try
            {
                await command.ExecuteNonQueryAsync(token);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                return false;
            }
        }

        return true;
    }
}
