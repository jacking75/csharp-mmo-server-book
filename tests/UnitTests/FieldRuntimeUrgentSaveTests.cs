using FieldServer.World;
using Xunit;

namespace UnitTests;

public class FieldRuntimeUrgentSaveTests
{
    [Fact]
    public async Task 진행_중인_저장_중_사망하면_완료_직후_사망_상태를_다시_저장한다()
    {
        await using var fixture = new FieldRuntimeFixture();
        await fixture.JoinAsync();

        fixture.Time.Advance(PlayerState.SaveOffset(fixture.Admission.CharacterId, TimeSpan.FromSeconds(5)));
        fixture.Handler.HoldSaves = true;
        fixture.Runtime.RunTick(fixture.Time.GetTimestamp());
        await fixture.Handler.SaveStarted.Task;

        Assert.True(fixture.World.TryGet(fixture.Admission.AdmissionId, out var player));
        player.ApplyDamage(int.MaxValue, fixture.Time.GetUtcNow().ToUnixTimeMilliseconds(), out var died);
        Assert.True(died);

        player.RequestUrgentSave();

        fixture.Handler.HoldSaves = false;
        fixture.Handler.AllowSave.TrySetResult(true);
        for (var attempt = 0; fixture.Handler.SaveCount < 2 && attempt < 100; attempt++)
        {
            fixture.Runtime.RunTick(fixture.Time.GetTimestamp());
            await Task.Delay(1);
        }

        Assert.Equal(2, fixture.Handler.SaveCount);
        Assert.Equal(0, fixture.Handler.SaveDeadAtUnixMs[0]);
        Assert.True(fixture.Handler.SaveDeadAtUnixMs[1] > 0);
    }
}
