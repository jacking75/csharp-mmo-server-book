using SharedProtocol;
using SharedWorld;

namespace FieldServer.World;

/// <summary>
/// 활성 맵의 NPC 한 마리다. 이동·HP·사망·리스폰을 모두 Field 틱 안에서 처리한다.
/// 예전에는 NPCServer가 HP를 소유해 공격 한 번마다 서버 간 HTTP 왕복이 있었고, 그 왕복이 게임 루프 안에 있었다.
/// 지금은 NPCServer가 Field 없는 맵만 맡는다.
/// </summary>
public sealed class FieldNpc(NpcSpawnData spawn, NpcTypeData type, TimeProvider time)
{
    private readonly TimeProvider _time = time;
    private readonly NpcSpawnData _spawn = spawn;
    private long _diedAtTimestamp;
    private long _lastAttackTimestamp;
    private byte _patrolTarget = spawn.PatrolTarget;

    public long NpcId { get; } = spawn.NpcId;
    public int MapId { get; } = spawn.MapId;
    public NpcTypeData Type { get; } = type;
    public float X { get; private set; } = spawn.PositionX;
    public float Y { get; private set; } = spawn.PositionY;
    public int Hp { get; private set; } = type.MaxHp;
    public bool Alive => Hp > 0;
    public long AttackSequence { get; private set; }

    /// <summary>바라보는 방향을 1바이트 각도로 담는다.</summary>
    public byte Facing { get; private set; }

    /// <summary>위치를 뺀 상태(HP)가 바뀔 때마다 오른다. 세션별 delta가 이 값으로 실을지 정한다.</summary>
    public long SnapshotVersion { get; private set; }

    /// <summary>몇 번째 죽음인가. 보상 멱등 키의 일부라 같은 시체로 두 번 보상받을 수 없다.</summary>
    public long DeathSequence { get; private set; }

    public void Tick(long timestamp)
    {
        if (!Alive)
        {
            if (_time.GetElapsedTime(_diedAtTimestamp, timestamp) >= TimeSpan.FromMilliseconds(Type.RespawnMs))
            {
                Respawn();
            }

            return;
        }

        var targetX = _patrolTarget == 0 ? _spawn.SpawnX : _spawn.PatrolX;
        var targetY = _patrolTarget == 0 ? _spawn.SpawnY : _spawn.PatrolY;
        var dx = targetX - X;
        var dy = targetY - Y;
        var distance = MathF.Sqrt(dx * dx + dy * dy);
        if (distance <= 0.01f)
        {
            _patrolTarget = (byte)(1 - _patrolTarget);
            return;
        }

        var speed = Math.Clamp(_spawn.MoveSpeed, 0f, MovementLimits.MaxSpeedPerSecond);
        var step = Math.Min(speed * (float)FieldWorld.TickPeriod.TotalSeconds, distance);
        var x = X + dx / distance * step;
        var y = Y + dy / distance * step;
        if (!MapCatalog.IsWalkable(MapId, x, y))
        {
            _patrolTarget = (byte)(1 - _patrolTarget);
            return;
        }

        Facing = WorldCoordinate.EncodeFacing(x - X, y - Y, Facing);
        X = x;
        Y = y;
    }

    /// <summary>실제로 들어간 피해를 돌려준다. 이미 죽었으면 0이다.</summary>
    public int TakeDamage(int damage, long timestamp)
    {
        if (!Alive)
        {
            return 0;
        }

        var dealt = Math.Min(Hp, Math.Max(1, damage));
        Hp -= dealt;
        SnapshotVersion++;

        if (Hp == 0)
        {
            _diedAtTimestamp = timestamp;
            DeathSequence++;
        }

        return dealt;
    }

    /// <summary>NPC는 맞았을 때만 반격한다. 쿨다운이 있어야 연타로 무한 반격을 유도할 수 없다.</summary>
    public bool TryBeginAttack(long timestamp)
    {
        if (!Alive || Type.Attack <= 0)
        {
            return false;
        }

        if (_lastAttackTimestamp != 0
            && _time.GetElapsedTime(_lastAttackTimestamp, timestamp) < TimeSpan.FromMilliseconds(Type.AttackCooldownMs))
        {
            return false;
        }

        _lastAttackTimestamp = timestamp;
        AttackSequence++;
        SnapshotVersion++;
        return true;
    }

    private void Respawn()
    {
        Hp = Type.MaxHp;
        X = _spawn.SpawnX;
        Y = _spawn.SpawnY;
        _patrolTarget = 0;
        SnapshotVersion++;
    }

    /// <summary>시야에 처음 들어온 상대에게 보낼 전체 상태. 담을 그릇은 호출자가 재사용한다.</summary>
    public void FillEnter(NpcEnterData data)
    {
        data.NpcId = NpcId;
        data.NpcTypeId = _spawn.NpcTypeId;
        data.X = WorldCoordinate.Encode(X);
        data.Y = WorldCoordinate.Encode(Y);
        data.Facing = Facing;
        data.Hp = Hp;
        data.MaxHp = Type.MaxHp;
        data.AttackSequence = AttackSequence;
    }

    public void FillDelta(NpcDeltaData data, bool includeState)
    {
        data.NpcId = NpcId;
        data.X = WorldCoordinate.Encode(X);
        data.Y = WorldCoordinate.Encode(Y);
        data.Facing = Facing;
        data.State = includeState ? new NpcStateDelta { Hp = Hp, AttackSequence = AttackSequence } : null;
    }
}
