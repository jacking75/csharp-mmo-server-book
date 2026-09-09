using System.Reflection;
using DBWorkerServer;
using SharedPersistence;
using Xunit;

namespace UnitTests;

/// <summary>
/// SQL 문에 박아 둔 표·열 이름을 DB 방언에 맞게 감싼다. 파라미터나 다른 이름의 일부를 건드리면
/// 실행할 수 없는 SQL이 되므로 경계를 확인한다.
/// </summary>
public class SqlIdentifierQuoterTests
{
    // SqlIdentifierQuoter는 DBWorkerServer 안에서만 쓰는 internal 타입이라 리플렉션으로 부른다.
    private static readonly MethodInfo QuoteMethod = typeof(DbWorkerOptions).Assembly
        .GetType("DBWorkerServer.SqlIdentifierQuoter", throwOnError: true)!
        .GetMethod("Quote", BindingFlags.Public | BindingFlags.Static)!;

    private static string Quote(string sql, params string[] identifiers)
        => (string)QuoteMethod.Invoke(null, [sql, new SqliteDatabaseDialect(), identifiers])!;

    [Fact]
    public void Quote_식별자를_방언_따옴표로_감싼다()
        => Assert.Equal("SELECT \"SkillId\" FROM \"Skill\"", Quote("SELECT SkillId FROM Skill", "SkillId", "Skill"));

    [Fact]
    public void Quote_파라미터_이름은_감싸지_않는다()
        => Assert.Equal(
            "SELECT \"SkillId\" FROM \"Skill\" WHERE \"SkillId\"=@SkillId",
            Quote("SELECT SkillId FROM Skill WHERE SkillId=@SkillId", "SkillId", "Skill"));

    [Fact]
    public void Quote_더_긴_식별자를_먼저_바꿔_이름_일부를_건드리지_않는다()
        => Assert.Equal(
            "SELECT \"RequiredLevel\" FROM \"Skill\"",
            Quote("SELECT RequiredLevel FROM Skill", "Level", "Skill", "RequiredLevel"));
}
