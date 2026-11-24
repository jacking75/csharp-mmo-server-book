using SharedProtocol;
using SharedWorld;

namespace FieldServer.World;

// 피해·회복·사망·부활·보상, 스킬 쿨다운과 버프.
public sealed partial class PlayerState
{
    /// <summary>실제로 깎인 HP를 돌려준다. 이 피해로 죽었으면 <paramref name="died"/>가 true다.</summary>
    public int ApplyDamage(int damage, long nowUnixMs, out bool died)
    {
        died = false;
        if (Dead)
        {
            return 0;
        }

        // 방어 버프는 받는 피해를 백분율로 줄이지만 최소 1은 들어간다.
        var reduced = CombatFormula.Reduce(damage, BuffValue(SkillBuffKind.Defense));
        var dealt = Math.Min(Hp, reduced);
        _hp = Hp - dealt;
        Touch();

        if (_hp > 0)
        {
            return dealt;
        }

        DeadAtUnixMs = nowUnixMs;
        DirectionX = 0;
        DirectionY = 0;
        Dirty = true;
        died = true;
        return dealt;
    }

    /// <summary>회복한 양을 돌려준다. 이미 가득 찼거나 죽어 있으면 0이다.</summary>
    public int Heal(int amount)
    {
        if (Dead)
        {
            return 0;
        }

        var healed = Math.Clamp(amount, 0, MaxHp - Hp);
        _hp = Hp + healed;

        if (healed > 0)
        {
            Touch();
        }

        return healed;
    }

    /// <summary>부활을 받아 줄 수 있는 시각인지. 죽은 뒤 <paramref name="wait"/>가 지나야 한다.</summary>
    public bool ReviveReady(TimeSpan wait, long nowUnixMs) => Dead && nowUnixMs - DeadAtUnixMs >= (long)wait.TotalMilliseconds;

    public int ReviveRemainMs(TimeSpan wait, long nowUnixMs)
        => Dead ? (int)Math.Max(0, (long)wait.TotalMilliseconds - (nowUnixMs - DeadAtUnixMs)) : 0;

    public void Revive(float x, float y)
    {
        DeadAtUnixMs = 0;
        _statsDirty = true;
        _hp = MaxHp;
        _buffs.Clear();
        Touch();
        MoveTo(x, y);
    }

    /// <summary>보상 결과를 그대로 반영한다. 레벨업이면 최대 HP가 오르고 가득 채운다.</summary>
    public void ApplyReward(CombatRewardData reward)
    {
        var leveled = reward.Level != Level;
        Level = reward.Level;
        Exp = reward.Exp;
        Gold = reward.Gold;

        foreach (var skillId in reward.LearnedSkillIds)
        {
            _learnedSkills.Add(skillId);
        }

        Touch();

        if (!leveled)
        {
            return;
        }

        _statsDirty = true;
        if (!Dead)
        {
            _hp = MaxHp;
        }
    }

    public bool HasLearned(int skillId) => _learnedSkills.Contains(skillId);

    public IReadOnlyCollection<int> LearnedSkills => _learnedSkills;

    public bool SkillReady(int skillId, long timestamp)
        => !_cooldowns.TryGetValue(skillId, out var cooldown) || _time.GetElapsedTime(cooldown.StartedAt, timestamp) >= cooldown.Duration;

    public void StartCooldown(int skillId, int cooldownMs, long timestamp)
        => _cooldowns[skillId] = new Cooldown(timestamp, TimeSpan.FromMilliseconds(cooldownMs));

    /// <summary>기본 공격에도 쿨다운이 있다. 없으면 클라이언트가 무제한으로 연타할 수 있다.</summary>
    public bool AttackReady(long timestamp)
    {
        EnsureStats();
        return _lastAttackTimestamp == 0
            || _time.GetElapsedTime(_lastAttackTimestamp, timestamp) >= TimeSpan.FromMilliseconds(_base.AttackCooldownMs);
    }

    public long AttackSequence { get; private set; }

    public void StartAttackCooldown(long timestamp)
    {
        _lastAttackTimestamp = timestamp;
        AttackSequence++;
        Touch();
    }

    public int AttackCooldownMs
    {
        get
        {
            EnsureStats();
            return _base.AttackCooldownMs;
        }
    }

    /// <summary>같은 종류의 버프는 덮어써서 지속 시간을 새로 시작한다.</summary>
    public void ApplyBuff(SkillData skill, long timestamp)
    {
        // 표 검증이 막지만, 표가 어떻게 들어오든 이동 속도 버프가 벽 통과 걸음이 되지 않도록 한 번 더 묶는다.
        var value = Math.Clamp(skill.BuffValue, 0, SkillBuffLimits.MaxPercent(skill.BuffKind));
        _buffs[skill.BuffKind] = new ActiveBuff(skill.SkillId, value, timestamp, TimeSpan.FromMilliseconds(skill.DurationMs));
        Touch();
    }

    public void ExpireBuffs(long timestamp)
    {
        var expired = _buffs.Where(buff => Remaining(buff.Value, timestamp) <= TimeSpan.Zero).Select(buff => buff.Key).ToArray();
        foreach (var kind in expired)
        {
            _buffs.Remove(kind);
            Touch();
        }
    }

    private TimeSpan Remaining(ActiveBuff buff, long timestamp) => buff.Duration - _time.GetElapsedTime(buff.StartedAt, timestamp);

    /// <summary>버프가 올려 주는 값(%). 걸려 있지 않으면 0이다.</summary>
    public int BuffValue(SkillBuffKind kind) => _buffs.TryGetValue((byte)kind, out var buff) ? buff.Value : 0;
}
