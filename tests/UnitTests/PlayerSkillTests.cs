using FieldServer.World;
using Microsoft.Extensions.Time.Testing;
using SharedProtocol;
using Xunit;

namespace UnitTests;

/// <summary>
/// 쿨다운·버프는 "얼마나 지났나"에 걸린 규칙이라 FakeTimeProvider로 시계를 밀어 경계 시점을 그대로 본다.
/// 실제로 기다리지 않으므로 10초짜리 버프도 즉시 검증된다.
/// </summary>
public class PlayerSkillTests
{
    [Fact]
    public void SkillReady_쿨다운을_시작한_스킬만_막는다()
    {
        var time = new FakeTimeProvider();
        var player = FieldFixtures.Player(time);
        var now = time.GetTimestamp();

        Assert.True(player.SkillReady(1, now));
        player.StartCooldown(1, 3000, now);

        Assert.False(player.SkillReady(1, now));
        Assert.True(player.SkillReady(2, now));
    }

    [Fact]
    public void SkillReady_쿨다운은_CooldownMs_직전까지_유지되고_그_순간_풀린다()
    {
        var time = new FakeTimeProvider();
        var player = FieldFixtures.Player(time);
        player.StartCooldown(1, 3000, time.GetTimestamp());

        time.Advance(TimeSpan.FromMilliseconds(2999));
        Assert.False(player.SkillReady(1, time.GetTimestamp()));

        time.Advance(TimeSpan.FromMilliseconds(1));
        Assert.True(player.SkillReady(1, time.GetTimestamp()));
    }

    [Fact]
    public void ExpireBuffs_버프는_DurationMs_직전까지_남고_그_순간_사라진다()
    {
        var time = new FakeTimeProvider();
        var player = FieldFixtures.Player(time);
        var shout = FieldFixtures.Buff(2, SkillBuffKind.AttackPower, value: 40, durationMs: 10000);
        player.ApplyBuff(shout, time.GetTimestamp());

        time.Advance(TimeSpan.FromMilliseconds(9999));
        player.ExpireBuffs(time.GetTimestamp());
        var enter = Enter(player, time);
        Assert.Equal(40, player.BuffValue(SkillBuffKind.AttackPower));
        Assert.Equal(3, enter.Level);
        Assert.Equal(1, Assert.Single(enter.Buffs).RemainMs);

        time.Advance(TimeSpan.FromMilliseconds(1));
        player.ExpireBuffs(time.GetTimestamp());
        Assert.Equal(0, player.BuffValue(SkillBuffKind.AttackPower));
        Assert.Empty(Enter(player, time).Buffs);
    }

    [Fact]
    public void ApplyBuff_같은_종류의_버프는_덮어쓰고_지속_시간을_새로_시작한다()
    {
        var time = new FakeTimeProvider();
        var player = FieldFixtures.Player(time);
        player.ApplyBuff(FieldFixtures.Buff(2, SkillBuffKind.AttackPower, value: 40, durationMs: 10000), time.GetTimestamp());

        time.Advance(TimeSpan.FromMilliseconds(9000));
        player.ApplyBuff(FieldFixtures.Buff(3, SkillBuffKind.AttackPower, value: 60, durationMs: 10000), time.GetTimestamp());

        // 처음 버프였다면 이미 만료됐을 시점이지만 새로 시작했으므로 아직 살아 있다.
        time.Advance(TimeSpan.FromMilliseconds(5000));
        player.ExpireBuffs(time.GetTimestamp());
        Assert.Equal(60, player.BuffValue(SkillBuffKind.AttackPower));
        Assert.Single(Enter(player, time).Buffs);
    }

    [Fact]
    public void ApplyDamage_방어_버프만큼_받는_피해가_줄어든다()
    {
        var time = new FakeTimeProvider();
        var player = FieldFixtures.Player(time);
        player.ApplyBuff(FieldFixtures.Buff(4, SkillBuffKind.Defense, value: 50, durationMs: 8000), time.GetTimestamp());

        player.ApplyDamage(40, nowUnixMs: 1000, out var died);

        Assert.False(died);
        Assert.Equal(player.MaxHp - 20, player.Hp);
    }

    [Fact]
    public void ApplyDamage_방어_버프가_피해를_다_막아도_최소_1은_들어간다()
    {
        var time = new FakeTimeProvider();
        var player = FieldFixtures.Player(time);
        player.ApplyBuff(FieldFixtures.Buff(4, SkillBuffKind.Defense, value: 100, durationMs: 8000), time.GetTimestamp());

        player.ApplyDamage(40, nowUnixMs: 1000, out _);

        Assert.Equal(player.MaxHp - 1, player.Hp);
    }

    [Fact]
    public void Heal_최대치까지만_회복하고_회복한_양을_돌려준다()
    {
        var time = new FakeTimeProvider();
        var player = FieldFixtures.Player(time);
        player.ApplyDamage(40, nowUnixMs: 1000, out _);

        Assert.Equal(40, player.Heal(1000));
        Assert.Equal(player.MaxHp, player.Hp);
        Assert.Equal(0, player.Heal(1000));
    }

    /// <summary>시야에 처음 들어온 캐릭터에게 보내는 전체 상태. 버프 표시는 이 경로로 나간다(N02).</summary>
    private static PlayerEnterData Enter(PlayerState player, FakeTimeProvider time)
    {
        var data = new PlayerEnterData();
        player.FillEnter(data, time.GetTimestamp());
        return data;
    }
}
