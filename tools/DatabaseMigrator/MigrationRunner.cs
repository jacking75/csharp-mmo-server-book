using System.Data.Common;

using SharedPersistence;

namespace DatabaseMigrator;

/// <summary>저널이 본 한 마이그레이션의 상태.</summary>
public sealed record MigrationStatus(string Id, bool Applied, bool ChecksumChanged, bool Reversible, MigrationPhase Phase);

/// <summary>
/// 마이그레이션을 실제로 적용·회수한다. 세 Provider(SQLite·MySQL·PostgreSQL)를 모두 같은 코드로 돈다.
///
/// 예전에는 버전 사다리가 <c>tools/DatabaseSetup/Program.cs</c> 의 C# <c>if</c>문이었고 SQLite 경로가 박혀 있어서
/// <c>database/migrations/mysql</c>·<c>postgresql</c> 의 SQL은 실행되는 곳이 아예 없었다.
///
/// 저널은 <c>SchemaMigration</c> 표 하나다. 예전 <c>SchemaVersion</c>(숫자 하나)과 달리
/// "어느 스크립트를 적용했는가"를 이름으로 남기므로, 논리 DB마다 번호를 따로 세도 충돌하지 않는다.
/// </summary>
/// <param name="recordSteps">
/// 마이그레이션 스크립트의 문장마다 진행을 기록하는가. 기본은 MySQL일 때만 켠다.
/// MySQL은 DDL이 암묵적으로 커밋되어 스크립트 중간에 실패하면 앞 문장의 결과가 남는다. 저널에는 없는데 모양은 반쯤 바뀐
/// DB가 되고, 스크립트를 고쳐 다시 돌리면 첫 <c>ALTER TABLE</c>이 "Duplicate column"으로 막혔다.
/// 문장 진행을 <c>SchemaMigrationStep</c> 에 남기면 다시 돌릴 때 이미 끝난 문장은 건너뛰고 실패한 문장부터 이어 간다.
/// PostgreSQL·SQLite는 DDL도 트랜잭션 안이라 실패하면 통째로 되돌아가므로 필요 없다.
/// </param>
public sealed class MigrationRunner(IRelationalConnectionFactory connections, IDatabaseDialect dialect, string repositoryRoot, bool? recordSteps = null)
{
    private const string JournalTable = "SchemaMigration";
    private const string StepTable = "SchemaMigrationStep";
    private readonly bool _recordSteps = recordSteps ?? dialect.Provider == DatabaseProvider.MySql;

    /// <param name="connectionName"><see cref="RelationalDatabaseOptions.Connections"/> 의 논리 이름(Account·Master·GameWorld1 …).</param>
    /// <param name="database">마이그레이션 폴더 이름(account·master·game·log). 게임 월드가 여럿이어도 스크립트는 하나다.</param>
    /// <param name="targetOrder">여기까지만 올린다. null이면 끝까지 올린다.</param>
    /// <param name="allowContract">
    /// 축소를 적용해도 되는가. 기본은 <b>안 된다</b>이다 —
    /// 이미 돌고 있는 DB 에 축소를 얹는 것이 무중단 배포를 깨는 유일한 실수이기 때문이다.
    /// 아직 아무것도 적용되지 않은 빈 DB 는 이 판단에서 제외한다. 깨질 앱이 없기 때문이다.
    /// </param>
    public async Task<IReadOnlyList<string>> UpAsync(string connectionName, string database, int? targetOrder = null,
        bool allowContract = false, CancellationToken token = default)
    {
        var migrations = MigrationCatalog.Load(repositoryRoot, dialect.Provider, database);
        await using var connection = await connections.OpenAsync(connectionName, token);
        await EnsureJournalAsync(connection, token);
        var applied = await AppliedAsync(connection, token);
        // 빈 DB 는 "지금 이 스키마를 쓰고 있는 앱"이 없다. 사다리를 통째로 올리는 것이 유일한 길이다.
        var freshDatabase = applied.Count == 0;
        var executed = new List<string>();

        foreach (var migration in migrations.Where(migration => targetOrder is null || migration.Order <= targetOrder))
        {
            if (applied.TryGetValue(migration.Id, out var checksum))
            {
                if (checksum != migration.Checksum)
                    throw new InvalidOperationException(
                        $"이미 적용된 마이그레이션의 내용이 바뀌었다: {database}/{migration.Id}. 스크립트를 되돌리고 새 마이그레이션을 추가해야 한다.");
                continue;
            }

            if (migration.Phase == MigrationPhase.Contract && !allowContract && !freshDatabase)
                throw new InvalidOperationException(
                    $"축소 마이그레이션은 돌고 있는 DB 에 그냥 적용하지 않는다: {database}/{migration.Id}. "
                    + "옛 모양을 쓰는 프로세스가 모두 내려간 뒤 --allow-contract 로 적용한다(docs/operations-runbook.md 7절).");

            if (_recordSteps) await ApplyByStepsAsync(connection, migration, File.ReadAllText(migration.UpPath), token);
            else await ApplyAsync(connection, migration, File.ReadAllText(migration.UpPath), forward: true, token);
            executed.Add(migration.Id);
        }

        return executed;
    }

    /// <summary><paramref name="targetOrder"/> 번호까지만 남기고 그보다 뒤의 마이그레이션을 역순으로 되돌린다.</summary>
    public async Task<IReadOnlyList<string>> DownAsync(string connectionName, string database, int targetOrder, CancellationToken token = default)
    {
        var migrations = MigrationCatalog.Load(repositoryRoot, dialect.Provider, database);
        await using var connection = await connections.OpenAsync(connectionName, token);
        await EnsureJournalAsync(connection, token);
        var applied = await AppliedAsync(connection, token);
        var reverted = new List<string>();

        foreach (var migration in migrations.Where(migration => migration.Order > targetOrder).Reverse())
        {
            if (!applied.ContainsKey(migration.Id)) continue;
            if (migration.DownPath is null)
                throw new InvalidOperationException($"되돌리기 스크립트가 없다: {database}/{migration.Id}");
            await ApplyAsync(connection, migration, File.ReadAllText(migration.DownPath), forward: false, token);
            reverted.Add(migration.Id);
        }

        return reverted;
    }

    public async Task<IReadOnlyList<MigrationStatus>> StatusAsync(string connectionName, string database, CancellationToken token = default)
    {
        var migrations = MigrationCatalog.Load(repositoryRoot, dialect.Provider, database);
        await using var connection = await connections.OpenAsync(connectionName, token);
        await EnsureJournalAsync(connection, token);
        var applied = await AppliedAsync(connection, token);
        return [.. migrations.Select(migration => new MigrationStatus(migration.Id,
            applied.ContainsKey(migration.Id),
            applied.TryGetValue(migration.Id, out var checksum) && checksum != migration.Checksum,
            migration.DownPath is not null,
            migration.Phase))];
    }

    // 스크립트와 저널 기록을 한 트랜잭션에 묶는다. PostgreSQL·SQLite는 DDL도 트랜잭션 안이라 실패하면 통째로 되돌아간다.
    // MySQL은 DDL이 암묵적으로 커밋되므로 이 방식으로는 중간 실패가 반쯤 바뀐 DB를 남긴다 — 그래서 올리기는 ApplyByStepsAsync 를 쓴다.
    private async Task ApplyAsync(DbConnection connection, Migration migration, string script, bool forward, CancellationToken token)
    {
        await using var transaction = await connection.BeginTransactionAsync(token);
        try
        {
            await ExecuteAsync(connection, transaction, script, token);
            if (forward)
                await ExecuteAsync(connection, transaction,
                    $"INSERT INTO {Quote(JournalTable)} ({Quote("MigrationId")},{Quote("Checksum")},{Quote("AppliedAtUnixMs")}) VALUES (@id,@checksum,@appliedAt)", token,
                    ("@id", migration.Id), ("@checksum", migration.Checksum),
                    ("@appliedAt", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()));
            else
                await ExecuteAsync(connection, transaction, $"DELETE FROM {Quote(JournalTable)} WHERE {Quote("MigrationId")}=@id", token, ("@id", migration.Id));
            await transaction.CommitAsync(token);
        }
        catch (Exception exception)
        {
            await transaction.RollbackAsync(CancellationToken.None);
            throw new InvalidOperationException($"마이그레이션 실패: {(forward ? "up" : "down")} {migration.Id} — {exception.Message}", exception);
        }
    }

    /// <summary>
    /// 문장마다 실행하고 그 직후 <c>SchemaMigrationStep</c> 에 남긴다. 실패한 뒤 다시 돌리면 남은 기록 덕에 끝난 문장은 건너뛴다.
    /// 마지막 문장까지 끝나면 저널에 올리고 단계 기록을 지운다(둘은 DML이라 한 트랜잭션으로 묶인다).
    /// 한계: 문장이 끝난 직후 프로세스가 죽어 단계 기록이 남지 않은 아주 좁은 틈에서는 그 문장이 다시 실행된다.
    /// </summary>
    private async Task ApplyByStepsAsync(DbConnection connection, Migration migration, string script, CancellationToken token)
    {
        var statements = SqlScriptSplitter.Split(script);
        var done = await RecordedStepsAsync(connection, migration.Id, token);
        for (var index = 0; index < statements.Count; index++)
        {
            var hash = MigrationCatalog.ChecksumOf(statements[index]);
            if (done.TryGetValue(index + 1, out var recorded))
            {
                if (recorded != hash)
                    throw new InvalidOperationException(
                        $"이미 적용된 문장의 내용이 바뀌었다: {migration.Id} 문장 {index + 1}/{statements.Count}. 앞 문장을 되돌리고 새 마이그레이션을 추가해야 한다.");
                continue;
            }

            try
            {
                await ExecuteAsync(connection, null, statements[index], token);
                await ExecuteAsync(connection, null,
                    $"INSERT INTO {Quote(StepTable)} ({Quote("MigrationId")},{Quote("StepNo")},{Quote("StatementHash")}) VALUES (@id,@step,@hash)", token,
                    ("@id", migration.Id), ("@step", index + 1), ("@hash", hash));
            }
            catch (Exception exception)
            {
                throw new InvalidOperationException(
                    $"마이그레이션 실패: up {migration.Id} 문장 {index + 1}/{statements.Count} — {exception.Message}. "
                    + $"앞 {index}개 문장은 이미 적용되어 기록됐다. 원인을 고친 뒤 다시 실행하면 {index + 1}번째 문장부터 이어서 진행한다.", exception);
            }
        }

        await using var transaction = await connection.BeginTransactionAsync(token);
        try
        {
            await ExecuteAsync(connection, transaction,
                $"INSERT INTO {Quote(JournalTable)} ({Quote("MigrationId")},{Quote("Checksum")},{Quote("AppliedAtUnixMs")}) VALUES (@id,@checksum,@appliedAt)", token,
                ("@id", migration.Id), ("@checksum", migration.Checksum), ("@appliedAt", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()));
            await ExecuteAsync(connection, transaction, $"DELETE FROM {Quote(StepTable)} WHERE {Quote("MigrationId")}=@id", token, ("@id", migration.Id));
            await transaction.CommitAsync(token);
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None);
            throw;
        }
    }

    private async Task<Dictionary<int, string>> RecordedStepsAsync(DbConnection connection, string migrationId, CancellationToken token)
    {
        var steps = new Dictionary<int, string>();
        await using var command = connection.CreateCommand();
        command.CommandText = $"SELECT {Quote("StepNo")},{Quote("StatementHash")} FROM {Quote(StepTable)} WHERE {Quote("MigrationId")}=@id";
        var parameter = command.CreateParameter();
        parameter.ParameterName = "@id";
        parameter.Value = migrationId;
        command.Parameters.Add(parameter);
        await using var reader = await command.ExecuteReaderAsync(token);
        while (await reader.ReadAsync(token)) steps[reader.GetInt32(0)] = reader.GetString(1).Trim();
        return steps;
    }

    private async Task EnsureJournalAsync(DbConnection connection, CancellationToken token)
    {
        var idType = dialect.Provider == DatabaseProvider.Sqlite ? "TEXT" : "VARCHAR(64)";
        var suffix = dialect.Provider == DatabaseProvider.MySql ? " ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_bin" : string.Empty;
        await ExecuteAsync(connection, null,
            $"CREATE TABLE IF NOT EXISTS {Quote(JournalTable)} ("
            + $"{Quote("MigrationId")} {idType} NOT NULL PRIMARY KEY,"
            + $"{Quote("Checksum")} CHAR(64) NOT NULL,"
            + $"{Quote("AppliedAtUnixMs")} BIGINT NOT NULL){suffix}", token);
        if (_recordSteps)
            await ExecuteAsync(connection, null,
                $"CREATE TABLE IF NOT EXISTS {Quote(StepTable)} ("
                + $"{Quote("MigrationId")} {idType} NOT NULL,"
                + $"{Quote("StepNo")} INT NOT NULL,"
                + $"{Quote("StatementHash")} CHAR(64) NOT NULL,"
                + $"PRIMARY KEY ({Quote("MigrationId")},{Quote("StepNo")})){suffix}", token);
    }

    private async Task<Dictionary<string, string>> AppliedAsync(DbConnection connection, CancellationToken token)
    {
        var applied = new Dictionary<string, string>(StringComparer.Ordinal);
        await using var command = connection.CreateCommand();
        command.CommandText = $"SELECT {Quote("MigrationId")},{Quote("Checksum")} FROM {Quote(JournalTable)}";
        await using var reader = await command.ExecuteReaderAsync(token);
        while (await reader.ReadAsync(token)) applied[reader.GetString(0)] = reader.GetString(1).Trim();
        return applied;
    }

    private string Quote(string identifier) => dialect.QuoteIdentifier(identifier);

    private static async Task ExecuteAsync(DbConnection connection, DbTransaction? transaction, string sql, CancellationToken token,
        params (string Name, object Value)[] parameters)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            var parameter = command.CreateParameter();
            parameter.ParameterName = name;
            parameter.Value = value;
            command.Parameters.Add(parameter);
        }

        await command.ExecuteNonQueryAsync(token);
    }
}
