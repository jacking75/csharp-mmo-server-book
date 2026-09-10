using System.Collections.Generic;
using SharedPersistence;
using Xunit;

namespace UnitTests;

/// <summary>
/// 읽기 복제본과 커넥션 풀 상한(X03). 둘 다 연결 문자열을 만드는 한 곳에서 결정된다.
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
        };
        if (replica is not null) options.ReadReplicas["Master"] = replica;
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
