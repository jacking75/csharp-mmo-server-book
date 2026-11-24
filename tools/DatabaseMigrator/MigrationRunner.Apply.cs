using System.Data.Common;

namespace DatabaseMigrator;

// 마이그레이션 스크립트 하나를 실제로 실행하고 저널에 남기는 부분.
public sealed partial class MigrationRunner
{
    // 스크립트와 저널 기록을 한 트랜잭션에 묶는다. PostgreSQL·SQLite는 DDL도 트랜잭션 안이라 실패하면 통째로 되돌아간다.
    // MySQL은 DDL이 암묵적으로 커밋되므로 이 방식으로는 중간 실패가 반쯤 바뀐 DB를 남긴다 — 그래서 올리기는 ApplyByStepsAsync 를 쓴다.
    private async Task ApplyAsync(DbConnection connection, Migration migration, string script, bool forward, CancellationToken token)
    {
        await using var transaction = await connection.BeginTransactionAsync(token);
        try
        {
            await ExecuteAsync(connection, transaction, script, token);

            if (forward)
            {
                await InsertJournalAsync(connection, transaction, migration, token);
            }
            else
            {
                await ExecuteAsync(connection, transaction,
                    $"DELETE FROM {Quote(JournalTable)} WHERE {Quote("MigrationId")}=@id", token,
                    ("@id", migration.Id));
            }

            await transaction.CommitAsync(token);
        }
        catch (Exception exception)
        {
            await transaction.RollbackAsync(CancellationToken.None);
            throw new InvalidOperationException(
                $"마이그레이션 실패: {(forward ? "up" : "down")} {migration.Id} — {exception.Message}", exception);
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
                {
                    throw new InvalidOperationException(
                        $"이미 적용된 문장의 내용이 바뀌었다: {migration.Id} 문장 {index + 1}/{statements.Count}. 앞 문장을 되돌리고 새 마이그레이션을 추가해야 한다.");
                }

                continue;
            }

            await ApplyStepAsync(connection, migration, statements, index, hash, token);
        }

        await CompleteStepsAsync(connection, migration, token);
    }

    // 문장 하나를 실행하고 바로 그 진행을 단계 기록에 남긴다.
    private async Task ApplyStepAsync(DbConnection connection, Migration migration, IReadOnlyList<string> statements,
        int index, string hash, CancellationToken token)
    {
        try
        {
            await ExecuteAsync(connection, null, statements[index], token);
            await ExecuteAsync(connection, null,
                $"INSERT INTO {Quote(StepTable)} ({Quote("MigrationId")},{Quote("StepNo")},{Quote("StatementHash")})"
                + $" VALUES (@id,@step,@hash)", token,
                ("@id", migration.Id), ("@step", index + 1), ("@hash", hash));
        }
        catch (Exception exception)
        {
            throw new InvalidOperationException(
                $"마이그레이션 실패: up {migration.Id} 문장 {index + 1}/{statements.Count} — {exception.Message}. "
                + $"앞 {index}개 문장은 이미 적용되어 기록됐다. 원인을 고친 뒤 다시 실행하면 {index + 1}번째 문장부터 이어서 진행한다.", exception);
        }
    }

    // 모든 문장이 끝났다. 저널에 올리고 단계 기록을 지우는 일을 한 트랜잭션으로 묶는다.
    private async Task CompleteStepsAsync(DbConnection connection, Migration migration, CancellationToken token)
    {
        await using var transaction = await connection.BeginTransactionAsync(token);
        try
        {
            await InsertJournalAsync(connection, transaction, migration, token);
            await ExecuteAsync(connection, transaction,
                $"DELETE FROM {Quote(StepTable)} WHERE {Quote("MigrationId")}=@id", token,
                ("@id", migration.Id));
            await transaction.CommitAsync(token);
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None);
            throw;
        }
    }

    private Task InsertJournalAsync(DbConnection connection, DbTransaction transaction, Migration migration, CancellationToken token)
        => ExecuteAsync(connection, transaction,
            $"INSERT INTO {Quote(JournalTable)} ({Quote("MigrationId")},{Quote("Checksum")},{Quote("AppliedAtUnixMs")})"
            + $" VALUES (@id,@checksum,@appliedAt)", token,
            ("@id", migration.Id),
            ("@checksum", migration.Checksum),
            ("@appliedAt", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()));
}
