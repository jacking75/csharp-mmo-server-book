using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Options;
using SharedPersistence;
using Xunit;

namespace UnitTests;

/// <summary>
/// 표가 하나도 없는 빈 DB 파일로도 readiness가 200이던 결함. 접속 성공이 아니라 표의 존재를 본다.
/// </summary>
public sealed class SchemaProbeTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "schema-probe-" + Guid.NewGuid().ToString("N"));

    public SchemaProbeTests()
    {
        Directory.CreateDirectory(_root);

        // 서버 쪽 연결은 DB 파일을 만들지 않는다. 마이그레이션 전의 "빈 파일" 상태를 만든다.
        File.Create(Path.Combine(_root, "game.db")).Dispose();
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

    private SchemaProbe CreateProbe()
    {
        var options = new RelationalDatabaseOptions
        {
            Provider = "Sqlite",
            DataDirectory = _root,
            Connections = { ["Game"] = "Data Source=game.db;Mode=ReadWrite" },
        };

        return new SchemaProbe(new RelationalConnectionFactory(Options.Create(options)), new SqliteDatabaseDialect());
    }

    [Fact]
    public async Task 빈_DB는_접속되어도_준비되지_않았다고_답한다()
    {
        Assert.False(await CreateProbe().TablesExistAsync("Game", ["Character"], CancellationToken.None));
    }

    [Fact]
    public async Task 표가_모두_있어야_준비되었다고_답한다()
    {
        await using (var connection = new SqliteConnection($"Data Source={Path.Combine(_root, "game.db")}"))
        {
            await connection.OpenAsync();
            await using var create = connection.CreateCommand();
            create.CommandText = "CREATE TABLE Character (Id INTEGER)";
            await create.ExecuteNonQueryAsync();
        }

        var probe = CreateProbe();

        Assert.True(await probe.TablesExistAsync("Game", ["Character"], CancellationToken.None));
        Assert.False(await probe.TablesExistAsync("Game", ["Character", "CharacterRuntime"], CancellationToken.None));
    }
}
