using Xunit;

namespace UnitTests;

public class FieldRuntimeResilienceTests
{
    [Fact]
    public async Task 실패한_루프_커맨드_뒤에도_다음_커맨드를_처리한다()
    {
        await using var fixture = new FieldRuntimeFixture();
        var ran = false;

        fixture.Runtime.EnqueueLoopCommand(() => throw new InvalidOperationException("test failure"));
        fixture.Runtime.RunTick(fixture.Time.GetTimestamp());

        fixture.Runtime.EnqueueLoopCommand(() => ran = true);
        fixture.Runtime.RunTick(fixture.Time.GetTimestamp());

        Assert.True(ran);
    }
}
