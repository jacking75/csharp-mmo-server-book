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
public sealed partial class MigrationRunner(
    IRelationalConnectionFactory connections,
    IDatabaseDialect dialect,
    string repositoryRoot,
    bool? recordSteps = null)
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
                {
                    throw new InvalidOperationException(
                        $"이미 적용된 마이그레이션의 내용이 바뀌었다: {database}/{migration.Id}. 스크립트를 되돌리고 새 마이그레이션을 추가해야 한다.");
                }

                continue;
            }

            if (migration.Phase == MigrationPhase.Contract && !allowContract && !freshDatabase)
            {
                throw new InvalidOperationException(
                    $"축소 마이그레이션은 돌고 있는 DB 에 그냥 적용하지 않는다: {database}/{migration.Id}. "
                    + "옛 모양을 쓰는 프로세스가 모두 내려간 뒤 --allow-contract 로 적용한다(docs/operations-runbook.md 7절).");
            }

            if (_recordSteps)
            {
                await ApplyByStepsAsync(connection, migration, File.ReadAllText(migration.UpPath), token);
            }
            else
            {
                await ApplyAsync(connection, migration, File.ReadAllText(migration.UpPath), forward: true, token);
            }

            executed.Add(migration.Id);
        }

        return executed;
    }

    /// <summary><paramref name="targetOrder"/> 번호까지만 남기고 그보다 뒤의 마이그레이션을 역순으로 되돌린다.</summary>
    public async Task<IReadOnlyList<string>> DownAsync(string connectionName, string database, int targetOrder,
        CancellationToken token = default)
    {
        var migrations = MigrationCatalog.Load(repositoryRoot, dialect.Provider, database);
        await using var connection = await connections.OpenAsync(connectionName, token);
        await EnsureJournalAsync(connection, token);
        var applied = await AppliedAsync(connection, token);
        var reverted = new List<string>();

        foreach (var migration in migrations.Where(migration => migration.Order > targetOrder).Reverse())
        {
            if (!applied.ContainsKey(migration.Id))
            {
                continue;
            }

            if (migration.DownPath is null)
            {
                throw new InvalidOperationException($"되돌리기 스크립트가 없다: {database}/{migration.Id}");
            }

            await ApplyAsync(connection, migration, File.ReadAllText(migration.DownPath), forward: false, token);
            reverted.Add(migration.Id);
        }

        return reverted;
    }

    public async Task<IReadOnlyList<MigrationStatus>> StatusAsync(string connectionName, string database,
        CancellationToken token = default)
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
}
