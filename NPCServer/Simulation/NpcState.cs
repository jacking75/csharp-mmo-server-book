using SharedProtocol;

namespace NPCServer.Simulation;

/// <summary>
/// Field가 맡지 않은 맵의 NPC 한 마리다. 순찰 위치만 다룬다 —
/// 전투·HP·사망·리스폰은 활성 맵에서는 FieldServer가, 비활성 맵에서는 아무도 하지 않는다.
/// 이렇게 나눈 이유는 한 개체에 writer가 둘이면 어느 쪽 값이 맞는지 정할 수 없기 때문이다.
/// </summary>
public sealed class NpcState(NpcSpawnData data)
{
    private const float TickSeconds = 0.1f;

    public NpcSpawnData Data { get; } = data;
    public bool Dirty { get; private set; }

    public void Tick()
    {
        var targetX = Data.PatrolTarget == 0 ? Data.SpawnX : Data.PatrolX;
        var targetY = Data.PatrolTarget == 0 ? Data.SpawnY : Data.PatrolY;
        var dx = targetX - Data.PositionX;
        var dy = targetY - Data.PositionY;
        var distance = MathF.Sqrt(dx * dx + dy * dy);
        if (distance <= 0.01f)
        {
            TurnAround();
            return;
        }

        var step = Math.Min(Math.Clamp(Data.MoveSpeed, 0f, SharedWorld.MovementLimits.MaxSpeedPerSecond) * TickSeconds, distance);
        var x = Data.PositionX + dx / distance * step;
        var y = Data.PositionY + dy / distance * step;
        if (!SharedWorld.MapCatalog.IsWalkable(Data.MapId, x, y))
        {
            TurnAround();
            return;
        }

        Data.PositionX = x;
        Data.PositionY = y;
        Dirty = true;
    }

    private void TurnAround()
    {
        Data.PatrolTarget = (byte)(1 - Data.PatrolTarget);
        Dirty = true;
    }

    public NpcStateData Save() => new()
    {
        NpcId = Data.NpcId,
        PositionX = Data.PositionX,
        PositionY = Data.PositionY,
        PatrolTarget = Data.PatrolTarget,
        ExpectedVersion = Data.StateVersion,
    };

    public void Saved(NpcStateData saved)
    {
        if (saved.NpcId != Data.NpcId)
        {
            return;
        }

        Data.StateVersion = saved.StateVersion;
        Dirty = false;
    }
}
