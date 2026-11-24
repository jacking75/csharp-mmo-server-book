using System.Data.Common;
using DBWorkerServer;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SharedPersistence;
using SharedProtocol;
using SqlKata.Compilers;
using SqlKata.Execution;

// DB 예외 분류: 중복키는 즉시 업무 오류, 잠금 경합은 재시도.
internal static partial class DatabaseContractVerification
{
    /// <summary>
    /// 리포지토리가 DB 예외를 분류해 나누는지 본다. 중복키는 재시도해도 같은 결과이므로 즉시 업무 오류가 되고,
    /// 잠금 경합은 재시도로 넘긴다.
    /// </summary>
    private static async Task VerifyDatabaseFailureClassificationAsync(
        RelationalDatabaseOptions source,
        IDatabaseDialect dialect,
        IRelationalConnectionFactory factory,
        long accountId)
    {
        await VerifyDuplicateKeyClassificationAsync(source, dialect, factory, accountId);

        if (dialect.Provider != DatabaseProvider.Sqlite)
        {
            return;
        }

        await VerifyLockContentionClassificationAsync(source, dialect, factory, accountId);
    }

    private static async Task VerifyDuplicateKeyClassificationAsync(RelationalDatabaseOptions source, IDatabaseDialect dialect,
        IRelationalConnectionFactory factory, long accountId)
    {
        var q = dialect.QuoteIdentifier;
        var duplicateLog = new CapturingLogger<CharacterRepository>();
        var repository = new CharacterRepository(
            new RelationalConnectionFactory(Options.Create(CreateWorldOptions(source, "Game1"))),
            dialect,
            new DbWorkerOptions { WorldId = 1, WriterLeaseSeconds = 5 },
            duplicateLog);
        var nickname = $"F{Guid.NewGuid():N}"[..8];
        Require(await CreateCharacterAsync(repository, 1, accountId, nickname) > 0,
            "error classification: duplicate key setup create failed.");

        var duplicateKind = DatabaseErrorKind.Other;
        await using (var connection = await factory.OpenAsync("Game1"))
        {
            try
            {
                await ExecuteAsync(connection,
                    $"INSERT INTO {q("Character")} ({q("AccountId")},{q("Nickname")},{q("Exp")},{q("Level")},{q("Hp")},{q("Mp")},"
                    + $"{q("LocationX")},{q("LocationY")},{q("Gold")}) VALUES (9003,@name,0,1,100,50,1,1,0)",
                    ("@name", nickname));
            }
            catch (DbException exception)
            {
                duplicateKind = dialect.Classify(exception);
            }
        }

        Require(duplicateKind == DatabaseErrorKind.DuplicateKey,
            $"error classification: unique violation was classified as {duplicateKind}.");

        var duplicate = await CreateCharacterResponseAsync(repository, 1, accountId + 1, nickname);
        Require(duplicate.Result == (int)CharacterServiceResult.RequestConflict,
            $"error classification: duplicate nickname was not an immediate business error: {duplicate.Result}.");
        Require(duplicateLog.Contains(nameof(DatabaseErrorKind.DuplicateKey)),
            "error classification: duplicate key classification was not logged.");
    }

    // SQLite에서만 두 연결이 같은 파일을 동시에 쓰게 만들어 SQLITE_BUSY를 일으킨다.
    private static async Task VerifyLockContentionClassificationAsync(RelationalDatabaseOptions source, IDatabaseDialect dialect,
        IRelationalConnectionFactory factory, long accountId)
    {
        var fastFail = new FastFailSqliteConnectionFactory(CreateWorldOptions(source, "Game1"));
        var busyLog = new CapturingLogger<CharacterRepository>();
        var busyRepository = new CharacterRepository(fastFail, dialect,
            new DbWorkerOptions { WorldId = 1, WriterLeaseSeconds = 5 }, busyLog);
        var contended = await CreateCharacterAsync(busyRepository, 1, accountId + 2, $"B{Guid.NewGuid():N}"[..8]);
        Require(contended > 0, "error classification: lock contention setup create failed.");

        var busyKind = DatabaseErrorKind.Other;
        await using (var blocker = await factory.OpenAsync("Game1"))
        {
            await using var holding = await dialect.BeginWriteTransactionAsync(blocker);
            await using var blocked = await fastFail.OpenAsync("Game");
            try
            {
                await using var blockedTransaction = await dialect.BeginWriteTransactionAsync(blocked);
            }
            catch (DbException exception)
            {
                busyKind = dialect.Classify(exception);
            }

            await holding.RollbackAsync();
        }

        Require(busyKind == DatabaseErrorKind.Busy, $"error classification: SQLITE_BUSY was classified as {busyKind}.");

        // 첫 시도는 잠금 대기가 끝나 반드시 실패하고, 그 사이 경합이 풀리므로 재시도가 성공해야 한다.
        await using (var blocker = await factory.OpenAsync("Game1"))
        {
            var holding = await dialect.BeginWriteTransactionAsync(blocker);
            var recovering = busyRepository.AcquireAsync(new RuntimeAcquireRequest
            {
                WorldId = 1,
                CharacterId = contended,
                OwnerId = "db03:busy",
                RequestId = Guid.NewGuid().ToString("N")
            }, CancellationToken.None);
            await Task.Delay(FastFailSqliteConnectionFactory.LockTimeout * 1.5);
            await holding.RollbackAsync();
            await holding.DisposeAsync();

            var recovered = await recovering;
            Require(recovered.Result == 0, $"error classification: lock contention was not recovered by a retry: {recovered.Result}.");
        }

        Require(busyLog.Contains(nameof(DatabaseErrorKind.Busy)), "error classification: lock contention classification was not logged.");
    }

    /// <summary>분류 결과가 실제로 로그에 남는지 보려고 메시지를 모아 두는 검증 전용 로거다.</summary>
    private sealed class CapturingLogger<T> : ILogger<T>
    {
        private readonly List<string> _messages = [];

        public bool Contains(string text)
        {
            lock (_messages)
            {
                return _messages.Any(message => message.Contains(text, StringComparison.Ordinal));
            }
        }

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            lock (_messages)
            {
                _messages.Add(formatter(state, exception));
            }
        }
    }

    /// <summary>SQLITE_BUSY를 오래 기다리지 않고 예외로 받으려고 잠금 대기를 줄여 여는 검증 전용 연결 팩터리다.</summary>
    private sealed class FastFailSqliteConnectionFactory(RelationalDatabaseOptions options) : IRelationalConnectionFactory
    {
        public static readonly TimeSpan LockTimeout = TimeSpan.FromSeconds(1);

        public async Task<DbConnection> OpenAsync(string logicalName, CancellationToken cancellationToken = default)
        {
            var builder = new SqliteConnectionStringBuilder(options.GetConnectionString(logicalName))
            {
                DefaultTimeout = (int)LockTimeout.TotalSeconds
            };
            var connection = new SqliteConnection(builder.ToString());
            await connection.OpenAsync(cancellationToken);
            return connection;
        }

        // SQLite에는 읽기 복제본이 없다. 원본과 같은 연결을 돌려준다.
        public Task<DbConnection> OpenReadAsync(string logicalName, CancellationToken cancellationToken = default)
            => OpenAsync(logicalName, cancellationToken);

        public QueryFactory CreateQueryFactory(DbConnection connection) => new(connection, new SqliteCompiler());
    }
}
