using SharedProtocol;
using Xunit;

namespace UnitTests;

/// <summary>내부 서비스 키 비교(S02). 타이밍 세이프여야 한다는 것이 이 코드의 존재 이유다.</summary>
public class InternalSecurityTests
{
    [Theory]
    [InlineData("internal-key", "internal-key", true)]
    [InlineData("internal-key", "internal-kex", false)]
    [InlineData("internal-key", "internal-key-longer", false)]
    [InlineData("", "internal-key", false)]
    [InlineData("internal-key", "", false)]
    public void 키가_정확히_같을_때만_통과한다(string presented, string expected, bool matches)
        => Assert.Equal(matches, InternalSecurity.KeyMatches(presented, expected));

    [Fact]
    public void 빈_기대값은_어떤_키도_받아들이지_않는다()
    {
        Assert.False(InternalSecurity.KeyMatches(null, null));
        Assert.False(InternalSecurity.KeyMatches("anything", null));
    }
}
