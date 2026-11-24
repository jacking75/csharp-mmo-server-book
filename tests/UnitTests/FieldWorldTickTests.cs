using FieldServer.World;
using Microsoft.Extensions.Time.Testing;
using SharedProtocol;
using Xunit;

namespace UnitTests;

/// <summary>
/// 위치는 서버가 정한다. tick 한 번이 얼마나 나아가는지, 언제 멈추는지, 막힌 칸을 어떻게 다루는지 확인한다.
/// 좌표는 Map 1(Village)의 실제 지형을 쓴다.
/// </summary>
public class FieldWorldTickTests
{
    private const float Diagonal = 8.485281f;  // 12 * 0.70710678 (240px/s x 50ms = 12)

    private static (FieldWorld World, FakeTimeProvider Time, PlayerState Player) Spawn(float x = 1312f, float y = 896f)
    {
        var time = new FakeTimeProvider();
        var world = new FieldWorld(FieldFixtures.Stats(), FieldFixtures.NpcTypes(), time);

        Assert.True(world.TryAdd(FieldFixtures.Admission(), FieldFixtures.Runtime(x, y)));
        Assert.True(world.TryGet(FieldFixtures.AdmissionId, out var player));
        return (world, time, player);
    }

    private static void Move(FieldWorld world, long timestamp, sbyte directionX, sbyte directionY)
        => world.ApplyMove(
            FieldFixtures.AdmissionId, new MoveInput { Sequence = 1, DirectionX = directionX, DirectionY = directionY }, timestamp);

    [Fact]
    public void Tick_대각선_이동은_한_축_거리를_정규화한다()
    {
        var (world, time, player) = Spawn();
        var now = time.GetTimestamp();
        Move(world, now, 1, 1);

        world.Tick(now);

        // 정규화하지 않으면 축마다 12씩 움직여 대각선이 직선보다 빨라진다.
        Assert.Equal(1312f + Diagonal, player.X, 0.001f);
        Assert.Equal(896f + Diagonal, player.Y, 0.001f);
    }

    [Fact]
    public void Tick_이동속도_버프만큼_한_tick_거리가_늘어난다()
    {
        var (world, time, player) = Spawn();
        var now = time.GetTimestamp();
        player.ApplyBuff(FieldFixtures.Buff(5, SkillBuffKind.MoveSpeed, value: 50, durationMs: 10000), now);
        Move(world, now, 1, 0);

        world.Tick(now);

        Assert.Equal(1312f + FieldWorld.TickMoveDistance * 1.5f, player.X, 0.001f);
    }

    [Fact]
    public void Tick_입력이_250ms를_넘게_끊기면_멈춘다()
    {
        var moving = Spawn();
        Move(moving.World, moving.Time.GetTimestamp(), 1, 0);
        moving.Time.Advance(TimeSpan.FromMilliseconds(250));
        moving.World.Tick(moving.Time.GetTimestamp());

        Assert.Equal(1312f + FieldWorld.TickMoveDistance, moving.Player.X, 0.001f);

        var stopped = Spawn();
        Move(stopped.World, stopped.Time.GetTimestamp(), 1, 0);
        stopped.Time.Advance(TimeSpan.FromMilliseconds(251));
        stopped.World.Tick(stopped.Time.GetTimestamp());

        Assert.Equal(1312f, stopped.Player.X, 0.001f);
    }

    [Fact]
    public void Tick_막힌_축만_멈추고_다른_축은_움직인다()
    {
        // 강 서쪽 모래밭(타일 53,20)에서 동쪽으로 한 칸 가면 물이다.
        var (world, time, player) = Spawn(3455f, 1312f);
        var now = time.GetTimestamp();
        Move(world, now, 1, 1);

        world.Tick(now);

        Assert.Equal(3455f, player.X, 0.001f);
        Assert.Equal(1312f + Diagonal, player.Y, 0.001f);
    }
}
