using System;
using System.Collections.Generic;
using SharedPersistence;
using Xunit;

namespace UnitTests;

/// <summary>
/// 읽기 복제본과 커넥션 풀 상한. 둘 다 연결 문자열을 만드는 한 곳에서 결정된다.
/// </summary>
public class RelationalDatabaseOptionsTests
{
    private static RelationalDatabaseOptions MySql(string primary, string? replica = null, int maxPoolSize = 0)
    {
        var options = new RelationalDatabaseOptions
        {
            Provider = "MySql",
            Connections = new Dictionary<string, string> { ["Master"] = primary },
            MaxPoolSize = maxPoolSize,
            ConnectTimeoutSeconds = 0,
            CommandTimeoutSeconds = 0,
        };

        if (replica is not null)
        {
            options.ReadReplicas["Master"] = replica;
        }

        return options;
    }

    [Fact]
    public void 복제본이_없으면_읽기도_원본으로_간다()
    {
        var options = MySql("Server=primary;Database=master");

        Assert.Equal(options.GetConnectionString("Master"), options.GetReadConnectionString("Master"));
    }

    [Fact]
    public void 복제본이_있으면_읽기만_그쪽으로_간다()
    {
        var options = MySql("Server=primary;Database=master", "Server=replica;Database=master");

        Assert.Contains("Server=primary", options.GetConnectionString("Master"));
        Assert.Contains("Server=replica", options.GetReadConnectionString("Master"));
    }

    [Fact]
    public void 풀_상한은_원본과_복제본_양쪽에_붙는다()
    {
        var options = MySql("Server=primary;Database=master", "Server=replica;Database=master", maxPoolSize: 40);

        Assert.Contains("Maximum Pool Size=40", options.GetConnectionString("Master"));
        Assert.Contains("Maximum Pool Size=40", options.GetReadConnectionString("Master"));
    }

    [Fact]
    public void 상한을_두지_않으면_연결_문자열을_건드리지_않는다()
    {
        var options = MySql("Server=primary;Database=master");

        Assert.Equal("Server=primary;Database=master", options.GetConnectionString("Master"));
    }

    [Fact]
    public void 기본값은_연결_시한과_문장_시한과_풀_상한을_두_엔진의_열쇠_이름으로_정한다()
    {
        // 열쇠 이름이 틀리면 드라이버가 예외를 내거나(알 수 없는 열쇠) 조용히 무시한다.
        // 드라이버의 연결 문자열 해석기로 읽어 실제로 값이 들어갔는지 본다.
        var mySql = new RelationalDatabaseOptions { Provider = "MySql", Connections = { ["Game"] = "Server=db;Database=game" } };
        var mySqlParsed = new MySqlConnector.MySqlConnectionStringBuilder(mySql.GetConnectionString("Game"));

        Assert.Equal(3u, mySqlParsed.ConnectionTimeout);
        Assert.Equal(10u, mySqlParsed.DefaultCommandTimeout);
        Assert.Equal(64u, mySqlParsed.MaximumPoolSize);

        var postgres = new RelationalDatabaseOptions { Provider = "PostgreSql", Connections = { ["Game"] = "Host=db;Database=game" } };
        var postgresParsed = new Npgsql.NpgsqlConnectionStringBuilder(postgres.GetConnectionString("Game"));

        Assert.Equal(3, postgresParsed.Timeout);
        Assert.Equal(10, postgresParsed.CommandTimeout);
        Assert.Equal(64, postgresParsed.MaxPoolSize);
    }

    [Fact]
    public void 복제_지연을_견디지_못하는_DB에_복제본을_걸면_거절한다()
    {
        // 복제본을 쓸 수 있는 것은 Master 뿐이다. 이 검사가 없으면 실수가 조용하다 —
        // 에러가 아니라 옛 값이 오고, 그것은 "방금 산 아이템이 없다"로 나타난다.
        var options = new RelationalDatabaseOptions
        {
            Provider = "MySql",
            Connections = new Dictionary<string, string> { ["Game1"] = "Server=primary;Database=game1" },
        };
        options.ReadReplicas["Game1"] = "Server=replica;Database=game1";

        var failure = Assert.Throws<InvalidOperationException>(() => options.GetReadConnectionString("Game1"));

        Assert.Contains("Game1", failure.Message);
    }

    [Fact]
    public void SQLite에는_풀_상한을_붙이지_않는다()
    {
        // 파일 하나를 여는 것이라 풀 상한이 뜻이 없고, 알 수 없는 열쇠를 넣으면 연결 자체가 실패한다.
        var options = new RelationalDatabaseOptions
        {
            Provider = "Sqlite",
            DataDirectory = System.IO.Path.GetTempPath(),
            Connections = new Dictionary<string, string> { ["Master"] = "Data Source=master.db;Mode=ReadWrite" },
            MaxPoolSize = 40,
        };

        Assert.DoesNotContain("Maximum Pool Size", options.GetConnectionString("Master"));
    }
}
