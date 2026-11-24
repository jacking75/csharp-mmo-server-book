using SharedProtocol;

namespace FieldServer.World;

// 다른 세션의 시야(Enter·Delta)와 자기 상태창(CharacterProgress)에 실을 값.
public sealed partial class PlayerState
{
    /// <summary>시야에 처음 들어온 상대에게 보낼 전체 상태를 채운다. 담을 그릇은 호출자가 재사용한다.</summary>
    public void FillEnter(PlayerEnterData data, long timestamp)
    {
        data.CharacterId = Admission.CharacterId;
        data.NickName = Admission.NickName;
        data.X = WorldCoordinate.Encode(X);
        data.Y = WorldCoordinate.Encode(Y);
        data.Facing = Facing;
        data.Appearance = Appearance;
        data.Hp = Hp;
        data.MaxHp = MaxHp;
        data.Level = Level;
        data.Dead = Dead;
        data.Buffs = BuffSnapshot(timestamp);
        data.AttackSequence = AttackSequence;
    }

    /// <summary>이미 보이는 상대에게 보낼 변화를 채운다. 위치는 늘 싣고 나머지는 바뀌었을 때만 싣는다.</summary>
    public void FillDelta(PlayerDeltaData data, bool includeState, long timestamp)
    {
        data.CharacterId = Admission.CharacterId;
        data.X = WorldCoordinate.Encode(X);
        data.Y = WorldCoordinate.Encode(Y);
        data.Facing = Facing;
        data.State = includeState
            ? new PlayerStateDelta { Hp = Hp, Level = Level, Dead = Dead, Buffs = BuffSnapshot(timestamp), AttackSequence = AttackSequence }
            : null;
    }

    public CharacterProgress Progress() => new()
    {
        CharacterId = Admission.CharacterId,
        Level = Level,
        Exp = Exp,
        NeedExp = NeedExp,
        Gold = Gold,
        MaxHp = MaxHp,
        Attack = Attack,
        Defence = Defence,
    };

    private PlayerBuffData[] BuffSnapshot(long timestamp) => _buffs
        .Select(buff => new PlayerBuffData
        {
            SkillId = buff.Value.SkillId,
            BuffKind = buff.Key,
            Value = buff.Value.Value,
            RemainMs = (int)Math.Max(0, Remaining(buff.Value, timestamp).TotalMilliseconds),
        })
        .ToArray();
}
