using DatabaseMigrator;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Options;
using SharedPersistence;
using Xunit;

namespace UnitTests;

/// <summary>
/// MySQL은 DDL이 암묵적으로 커밋되어 마이그레이션이 중간에 실패하면 앞 문장의 결과가 남는다.
/// 문장 진행 기록(recordSteps)은 그 상태에서 다시 돌려도 이어서 끝나게 한다. MySQL 없이 같은 모양을 보려고
/// SQLite에서 기록 모드를 켜고, 문장마다 자동 커밋되는 상태를 흉내 낸다.
/// </summary>
public sealed class MigrationRunnerStepTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "migration-steps-" + Guid.NewGuid().ToString("N"));

    private string ScriptPath => Path.Combine(_root, "database", "migrations", "sqlite", "game", "0001_steps.sql");

    public MigrationRunnerStepTests()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(ScriptPath)!);
        Directory.CreateDirectory(Path.Combine(_root, "data"));

        // 서버 쪽 연결은 DB 파일을 만들지 않는다(ReadWrite). 스키마의 주인인 도구가 만든다고 보고 빈 파일을 둔다.
        File.Create(Path.Combine(_root, "data", "game.db")).Dispose();
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();

        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private MigrationRunner CreateRunner()
    {
        var options = new RelationalDatabaseOptions
        {
            Provider = "Sqlite",
            DataDirectory = Path.Combine(_root, "data"),
            Connections = { ["Target"] = "Data Source=game.db;Mode=ReadWriteCreate" },
        };

        return new MigrationRunner(
            new RelationalConnectionFactory(Options.Create(options)), new SqliteDatabaseDialect(), _root, recordSteps: true);
    }

    [Fact]
    public async Task 중간_문장이_실패한_뒤_고쳐서_다시_돌리면_끝난_문장은_건너뛰고_이어간다()
    {
        // 둘째 문장이 틀렸다. 첫 문장(CREATE TABLE First)은 이미 반영된 채 남는다.
        File.WriteAllText(ScriptPath,
            "CREATE TABLE First (Id INTEGER);\nINSERT INTO NoSuchTable VALUES (1);\nCREATE TABLE Third (Id INTEGER);");
        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => CreateRunner().UpAsync("Target", "game"));
        Assert.Contains("문장 2/3", failure.Message);

        // 스크립트를 고쳐 다시 돌린다. 첫 문장을 또 실행했다면 "table First already exists"로 막힌다.
        File.WriteAllText(ScriptPath,
            "CREATE TABLE First (Id INTEGER);\nCREATE TABLE Second (Id INTEGER);\nCREATE TABLE Third (Id INTEGER);");
        var executed = await CreateRunner().UpAsync("Target", "game");

        Assert.Equal(["0001_steps"], executed);

        var status = Assert.Single(await CreateRunner().StatusAsync("Target", "game"));
        Assert.True(status.Applied);
    }

    [Fact]
    public async Task 이미_적용된_문장을_고치면_거절한다()
    {
        File.WriteAllText(ScriptPath, "CREATE TABLE First (Id INTEGER);\nINSERT INTO NoSuchTable VALUES (1);");
        await Assert.ThrowsAsync<InvalidOperationException>(() => CreateRunner().UpAsync("Target", "game"));

        // 이미 반영된 첫 문장이 바뀌면, 저널이 말하는 모양과 DB의 실제 모양이 어긋난 채 진행하게 된다.
        File.WriteAllText(ScriptPath, "CREATE TABLE Renamed (Id INTEGER);\nCREATE TABLE Second (Id INTEGER);");
        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => CreateRunner().UpAsync("Target", "game"));
        Assert.Contains("이미 적용된 문장의 내용이 바뀌었다", failure.Message);
    }

    [Fact]
    public async Task 끝까지_적용된_마이그레이션의_내용을_고치면_다시_올리지_않고_거절한다()
    {
        File.WriteAllText(ScriptPath, "CREATE TABLE First (Id INTEGER);");
        await CreateRunner().UpAsync("Target", "game");

        // 이미 나간 스크립트를 고쳐 쓰면 환경마다 DB 모양이 달라진다. 새 마이그레이션을 더하라고 막아야 한다.
        File.WriteAllText(ScriptPath, "CREATE TABLE First (Id INTEGER, Extra TEXT);");

        var status = Assert.Single(await CreateRunner().StatusAsync("Target", "game"));
        Assert.True(status.ChecksumChanged);

        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => CreateRunner().UpAsync("Target", "game"));
        Assert.Contains("이미 적용된 마이그레이션의 내용이 바뀌었다", failure.Message);
    }

    [Fact]
    public async Task 줄_끝_문자만_바뀐_스크립트는_변경으로_보지_않는다()
    {
        // 저장소가 CRLF·LF로 갈려 체크섬이 달라지면 이미 적용된 모든 DB가 거짓 경보를 낸다.
        File.WriteAllText(ScriptPath, "CREATE TABLE First (Id INTEGER);\nCREATE TABLE Second (Id INTEGER);");
        await CreateRunner().UpAsync("Target", "game");

        File.WriteAllText(ScriptPath, "CREATE TABLE First (Id INTEGER);\r\nCREATE TABLE Second (Id INTEGER);");

        Assert.Empty(await CreateRunner().UpAsync("Target", "game"));
    }

    [Fact]
    public void 문자열과_주석_안의_세미콜론은_문장_경계가_아니다()
    {
        var statements = SqlScriptSplitter.Split("""
            -- 주석; 이 세미콜론은 경계가 아니다
            INSERT INTO Note VALUES ('a;b', "c;d", `e;f`);
            /* 블록; 주석 */ UPDATE Note SET Text = 'it''s;ok';
            """);

        Assert.Equal(2, statements.Count);
        Assert.Equal("INSERT INTO Note VALUES ('a;b', \"c;d\", `e;f`)", statements[0]);
        Assert.Equal("UPDATE Note SET Text = 'it''s;ok'", statements[1]);
    }
}
