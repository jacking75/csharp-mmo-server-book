using FieldServer.World;
using Xunit;

namespace UnitTests;

/// <summary>저장 응답이 유실돼 결과를 모르는 채로 다음 저장이 나가도 DB 버전과 어긋나지 않는다.</summary>
public class FieldRuntimeSaveReplayTests
{
    [Fact]
    public async Task 저장_응답이_유실되면_같은_요청_번호로_먼저_확인한_뒤_새_버전으로_저장한다()
    {
        await using var fixture = new FieldRuntimeFixture();
        await fixture.JoinAsync();
        fixture.Handler.LoseResponseOfSaveNumber = 1;

        fixture.Time.Advance(PlayerState.SaveOffset(fixture.Admission.CharacterId, TimeSpan.FromSeconds(5)));
        fixture.Runtime.RunTick(fixture.Time.GetTimestamp());
        for (var attempt = 0; fixture.Handler.SaveCount < 1 && attempt < 100; attempt++)
        {
            await Task.Delay(1);
        }

        Assert.True(fixture.World.TryGet(fixture.Admission.AdmissionId, out var player));

        // 저장 실패 완료는 다음 틱에 반영된다.
        for (var attempt = 0; player.UnconfirmedSave is null && attempt < 100; attempt++)
        {
            fixture.Runtime.RunTick(fixture.Time.GetTimestamp());
            await Task.Delay(1);
        }

        var leaving = fixture.Runtime.LeaveAsync(
            fixture.Admission.GatewayInstanceId, fixture.Admission.AdmissionId, CancellationToken.None);
        await fixture.PumpAsync(leaving);

        Assert.True(await leaving);
        // 1번: 반영됐지만 응답 유실. 2번: 같은 요청 번호 재전송이 첫 결과를 재생해 버전 2를 알려 준다. 3번: 그 버전으로 새 저장이 성공한다.
        Assert.Equal([1, 1, 2], fixture.Handler.SaveVersions);
        Assert.Equal(3, fixture.Handler.VersionOf(fixture.Admission.CharacterId));
        Assert.Equal(1, fixture.Handler.ReleaseCount);
    }
}
