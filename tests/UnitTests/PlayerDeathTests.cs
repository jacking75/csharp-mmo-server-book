using FieldServer.World;
using Microsoft.Extensions.Time.Testing;
using SharedProtocol;
using Xunit;

namespace UnitTests;

/// <summary>
/// 사망은 인메모리 플래그가 아니라 저장되는 상태다(G03). 저장 값에 HP와 사망 시각이 들어가는지,
/// 그 값으로 다시 만든 캐릭터가 죽은 채로 살아나는지 확인한다.
/// </summary>
public class PlayerDeathTests
{
    [Fact]
    public void HP가_0이_되면_죽고_그_자리에서_부활하지_않는다()
    {
        var player = FieldFixtures.Player(new FakeTimeProvider(), level: 1);

        var dealt = player.ApplyDamage(1000, nowUnixMs: 5000, out var died);

        Assert.True(died);
        Assert.True(player.Dead);
        Assert.Equal(100, dealt);      // 남은 HP 이상은 깎이지 않는다
        Assert.Equal(0, player.Hp);
        Assert.Equal(5000, player.DeadAtUnixMs);
    }

    [Fact]
    public void 죽어_있으면_이동_입력도_회복도_받지_않는다()
    {
        var time = new FakeTimeProvider();
        var player = FieldFixtures.Player(time, level: 1);
        player.ApplyDamage(1000, nowUnixMs: 5000, out _);

        Assert.False(player.SetInput(new MoveInput { Sequence = 1, DirectionX = 1 }, time.GetTimestamp()));
        Assert.Equal(0, player.Heal(50));
        Assert.Equal(0, player.ApplyDamage(10, nowUnixMs: 6000, out var diedAgain));
        Assert.False(diedAgain);
    }

    [Fact]
    public void 부활은_대기_시간이_지나야_받아_준다()
    {
        var player = FieldFixtures.Player(new FakeTimeProvider(), level: 1);
        player.ApplyDamage(1000, nowUnixMs: 5000, out _);
        var wait = TimeSpan.FromSeconds(5);

        Assert.False(player.ReviveReady(wait, nowUnixMs: 9999));
        Assert.Equal(1, player.ReviveRemainMs(wait, nowUnixMs: 9999));
        Assert.True(player.ReviveReady(wait, nowUnixMs: 10000));
        Assert.Equal(0, player.ReviveRemainMs(wait, nowUnixMs: 10000));
    }

    [Fact]
    public void 부활하면_만피로_돌아오고_지정한_자리로_옮겨진다()
    {
        var player = FieldFixtures.Player(new FakeTimeProvider(), level: 1);
        player.ApplyDamage(1000, nowUnixMs: 5000, out _);

        player.Revive(1312f, 896f);

        Assert.False(player.Dead);
        Assert.Equal(0, player.DeadAtUnixMs);
        Assert.Equal(player.MaxHp, player.Hp);
        Assert.Equal(1312f, player.X);
    }

    [Fact]
    public void 저장값에_HP와_사망_시각이_들어가고_재접속해도_사망_상태가_이어진다()
    {
        var time = new FakeTimeProvider();
        var player = FieldFixtures.Player(time, level: 1);
        player.ApplyDamage(1000, nowUnixMs: 5000, out _);

        var save = player.CreateSave();
        Assert.Equal(0, save.Hp);
        Assert.Equal(5000, save.DeadAtUnixMs);

        // 저장한 값을 그대로 넣어 다시 만든다 = 재접속.
        var runtime = FieldFixtures.Runtime(level: 1);
        runtime.Hp = save.Hp;
        runtime.DeadAtUnixMs = save.DeadAtUnixMs;
        var rejoined = new PlayerState(FieldFixtures.Admission(), runtime, FieldFixtures.Stats(), time);

        Assert.True(rejoined.Dead);
        Assert.Equal(0, rejoined.Hp);
    }

    [Fact]
    public void 살아_있는_상태로_저장한_HP는_그대로_이어진다()
    {
        var time = new FakeTimeProvider();
        var player = FieldFixtures.Player(time, level: 1);
        player.ApplyDamage(30, nowUnixMs: 5000, out _);

        var runtime = FieldFixtures.Runtime(level: 1);
        runtime.Hp = player.CreateSave().Hp;
        var rejoined = new PlayerState(FieldFixtures.Admission(), runtime, FieldFixtures.Stats(), time);

        Assert.False(rejoined.Dead);
        Assert.Equal(70, rejoined.Hp);
    }

    [Fact]
    public void 한_번도_저장한_적_없는_캐릭터는_만피로_시작한다()
    {
        var runtime = FieldFixtures.Runtime(level: 1);
        runtime.Hp = 0;
        var player = new PlayerState(FieldFixtures.Admission(), runtime, FieldFixtures.Stats(), new FakeTimeProvider());

        Assert.False(player.Dead);
        Assert.Equal(100, player.Hp);
    }
}
