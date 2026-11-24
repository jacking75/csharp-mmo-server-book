using FieldServer.World;
using Xunit;

namespace UnitTests;

/// <summary>주기 저장과 퇴장이 겹쳐도 version 충돌 없이 lease를 반납한다.</summary>
public class FieldRuntimeLeaveTests
{
    [Fact]
    public async Task 정상_종료는_접속자를_한_명씩이_아니라_함께_저장하고_반납한다()
    {
        await using var fixture = new FieldRuntimeFixture();
        const int characters = 10;
        for (var id = 1; id <= characters; id++)
        {
            await fixture.JoinAsync(Admission(id));
        }

        var draining = fixture.Runtime.DrainAsync(CancellationToken.None);
        var ticks = 0;
        for (; !draining.IsCompleted && ticks < 200; ticks++)
        {
            fixture.Runtime.RunTick(fixture.Time.GetTimestamp());
            await Task.Delay(1);
        }

        await draining;

        Assert.Equal(characters, fixture.Handler.ReleaseCount);
        Assert.Empty(fixture.World.Players);

        // 한 명씩이면 1인당 게임 루프 왕복이 두 번이라 최소 20틱이 든다. 함께 내보내면 틱 대기가 겹친다.
        Assert.True(ticks < characters * 2, $"Drain took {ticks} ticks.");
    }

    [Fact]
    public async Task 진행_중인_주기_저장을_기다린_뒤_최신_버전으로_저장하고_반납한다()
    {
        await using var fixture = new FieldRuntimeFixture();
        await fixture.JoinAsync();

        fixture.Time.Advance(PlayerState.SaveOffset(fixture.Admission.CharacterId, TimeSpan.FromSeconds(5)));
        fixture.Handler.HoldSaves = true;
        fixture.Runtime.RunTick(fixture.Time.GetTimestamp());
        await fixture.Handler.SaveStarted.Task;

        var leaving = fixture.Runtime.LeaveAsync(
            fixture.Admission.GatewayInstanceId, fixture.Admission.AdmissionId, CancellationToken.None);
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

        var leaving = fixture.Runtime.LeaveAsync(
            fixture.Admission.GatewayInstanceId, fixture.Admission.AdmissionId, CancellationToken.None);
        await fixture.PumpAsync(leaving);

        Assert.True(await leaving);
        Assert.Equal(1, fixture.Handler.ReleaseCount);
    }

    private static SharedProtocol.FieldJoinRequest Admission(int id)
    {
        var admission = FieldFixtures.Admission();
        admission.AdmissionId = $"admission-{id}";
        admission.SessionId = $"session-{id}";
        admission.CharacterId = id;
        admission.AccountId = id;
        admission.NickName = $"Tester{id}";
        return admission;
    }
}
