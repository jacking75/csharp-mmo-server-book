using LoginServer.Application;
using Xunit;

namespace UnitTests;

/// <summary>
/// 클라이언트 강제 업데이트 판정(X05). 프로토콜 버전(S04)과 달리 이쪽은 콘텐츠가 맞는지를 본다.
/// </summary>
public class ClientAccessTests
{
    private static ClientAccessOptions Minimum(string version) => new() { MinimumClientVersion = version };

    [Theory]
    [InlineData("1.0.0", true)]
    [InlineData("1.0.1", true)]
    [InlineData("2.0.0", true)]
    [InlineData("0.9.9", false)]
    public void 기준_버전보다_낮은_클라이언트만_거절한다(string clientVersion, bool accepted)
        => Assert.Equal(accepted, Minimum("1.0.0").AcceptsClientVersion(clientVersion));

    [Fact]
    public void 버전을_보내지_않으면_거절한다()
    {
        // 버전을 보내지 않는 빌드는 검사를 켜기 전의 것이다. 그것이 곧 업데이트 대상이다.
        Assert.False(Minimum("1.0.0").AcceptsClientVersion(string.Empty));
        Assert.False(Minimum("1.0.0").AcceptsClientVersion("not-a-version"));
    }

    [Fact]
    public void 기준을_두지_않으면_검사하지_않는다()
    {
        Assert.True(Minimum(string.Empty).AcceptsClientVersion(string.Empty));
        Assert.True(Minimum("   ").AcceptsClientVersion("0.1"));
    }

    [Fact]
    public void 읽을_수_없는_기준은_검사를_끈_것으로_본다()
    {
        // 설정 오타 하나로 전 사용자가 로그인하지 못하는 쪽이 훨씬 큰 사고다.
        Assert.True(Minimum("latest").AcceptsClientVersion(string.Empty));
    }

    [Fact]
    public void 이_빌드는_기본_기준을_통과한다()
        => Assert.True(Minimum("1.0.0").AcceptsClientVersion(SharedProtocol.ClientBuild.Version));
}
