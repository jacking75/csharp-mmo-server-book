using FieldServer.World;
using Xunit;

namespace UnitTests;

/// <summary>주기 저장과 퇴장이 겹쳐도 version 충돌 없이 lease를 반납한다(R03).</summary>
public class FieldRuntimeLeaveTests
{
    [Fact]
    public async Task 진행_중인_주기_저장을_기다린_뒤_최신_버전으로_저장하고_반납한다()
    {
        await using var fixture = new FieldRuntimeFixture();
        await fixture.JoinAsync();
        fixture.Time.Advance(PlayerState.SaveOffset(fixture.Admission.CharacterId, TimeSpan.FromSeconds(5)));
        fixture.Handler.HoldSaves = true;
        fixture.Runtime.RunTick(fixture.Time.GetTimestamp());
        await fixture.Handler.SaveStarted.Task;

        var leaving = fixture.Runtime.LeaveAsync(fixture.Admission.GatewayInstanceId, fixture.Admission.AdmissionId, CancellationToken.None);
        fixture.Runtime.RunTick(fixture.Time.GetTimestamp());
        fixture.Handler.HoldSaves = false;
        fixture.Handler.AllowSave.SetResult(true);
        await fixture.PumpAsync(leaving);

        Assert.True(await leaving);
        Assert.Equal([1, 2], fixture.Handler.SaveVersions);
        Assert.Equal(1, fixture.Handler.ReleaseCount);
    }

    [Fact]
    public async Task 마지막_저장이_실패해도_lease를_반납한다()
    {
        await using var fixture = new FieldRuntimeFixture();
        await fixture.JoinAsync();
        fixture.Handler.FailSaveNumber = 1;

        var leaving = fixture.Runtime.LeaveAsync(fixture.Admission.GatewayInstanceId, fixture.Admission.AdmissionId, CancellationToken.None);
        await fixture.PumpAsync(leaving);

        Assert.True(await leaving);
        Assert.Equal(1, fixture.Handler.ReleaseCount);
    }
}
