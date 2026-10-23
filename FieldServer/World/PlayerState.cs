using SharedProtocol;
using SharedWorld;
using FieldServer.Infrastructure;

namespace FieldServer.World;

// 버프·쿨다운·입력 제한은 모두 "얼마나 지났나"를 재므로 벽시계가 아니라 단조 증가 눈금(GetTimestamp)을 쓴다.
// 사망 시각만 예외로 벽시계(Unix ms)를 함께 들고 있다 — 그 값이 DB에 저장되어 재접속을 건너 살아남아야 하기 때문이다.
public sealed class PlayerState(FieldJoinRequest admission, RuntimeData runtime, StatCatalog stats, TimeProvider time)
{
    private static readonly TimeSpan InputWindow = TimeSpan.FromSeconds(1);
    /// <summary>1초 창에서 받는 이동 입력 수. Gateway의 이동 유입 한도는 이 값 이하여야 한다.</summary>
    public const int MaxInputsPerSecond = 30;
    private static readonly TimeSpan SaveFailureLimit = TimeSpan.FromSeconds(10);
    // 다음 주기 저장의 기준 시각과 그때까지의 간격. 첫 간격만 캐릭터마다 다르다.
    private long _saveAnchorTimestamp;
    private TimeSpan _saveDelay;

    public FieldJoinRequest Admission { get; } = admission;
    public long RouteEpoch { get; } = admission.RouteEpoch;
    public long StateVersion { get; private set; } = runtime.StateVersion;
    public long OwnerEpoch { get; } = runtime.OwnerEpoch;
    public int MapId { get; private set; } = runtime.MapId;
    public int Level { get; private set; } = Math.Max(1, runtime.Level);
    public long Exp { get; private set; } = runtime.Exp;
    public long Gold { get; private set; } = runtime.Gold;
    public float X { get; private set; } = runtime.PositionX;
    public float Y { get; private set; } = runtime.PositionY;
    public uint LastInputSequence { get; private set; }
    public sbyte DirectionX { get; private set; }
    public sbyte DirectionY { get; private set; }

    /// <summary>바라보는 방향을 1바이트 각도로 담는다. 멈추면 마지막 방향을 유지한다.</summary>
    public byte Facing { get; private set; }

    /// <summary>
    /// 위치를 뺀 나머지 상태(HP·레벨·생사·버프)가 바뀔 때마다 오른다. 세션이 마지막으로 받아 간 값과
    /// 비교해 delta에 그 묶음을 실을지 정한다. DB 행 버전인 <see cref="StateVersion"/>과는 다른 것이다.
    /// </summary>
    public long SnapshotVersion { get; private set; }

    /// <summary>이 캐릭터가 자기 화면에 대해 알고 있는 것. 시야 비교의 기준이다.</summary>
    public SessionVision Vision { get; } = new();

    /// <summary>사람답지 않은 조작 흔적을 세어 둔다. 제재는 하지 않고 기록만 남긴다.</summary>
    public AnomalyWatch Anomalies { get; } = new(time);
    public long LastInputTimestamp { get; private set; }
    public bool Dirty { get; private set; }
    public bool MovementBlocked { get; private set; }
    public bool Transferring { get; private set; }
    public bool Saving { get; private set; }
    public EquipmentStateData Equipment { get; private set; } = runtime.Equipment ?? new EquipmentStateData { CharacterId = admission.CharacterId };
    public PlayerAppearance Appearance => Equipment.Appearance;

    /// <summary>사망 시각(Unix ms). 0이면 살아 있다. 이 값이 그대로 저장된다.</summary>
    public long DeadAtUnixMs { get; private set; } = runtime.DeadAtUnixMs;
    public bool Dead => DeadAtUnixMs > 0;

    /// <summary>이 캐릭터가 습득한 스킬. 습득하지 않은 스킬은 직업·레벨이 맞아도 쓸 수 없다.</summary>
    private readonly HashSet<int> _learnedSkills = [.. runtime.LearnedSkillIds];

    /// <summary>
    /// 같은 파티인 캐릭터들. Gateway가 파티가 바뀔 때마다 밀어 넣는다.
    /// 파티가 없으면 비어 있다. 경험치 분배 대상을 고를 때만 쓴다.
    /// </summary>
    public IReadOnlyList<long> PartyMemberIds { get; private set; } = [];

    public void SetPartyMembers(IReadOnlyList<long> memberIds) => PartyMemberIds = memberIds;

    /// <summary>
    /// 골드를 DB가 말한 값으로 맞춘다. Field는 골드를 스스로 바꾸지 않는다 —
    /// 상점·우편·거래는 모두 DBWorker 트랜잭션이 정하고, 여기서는 화면에 보일 값만 따라간다.
    /// </summary>
    public void SetGold(long gold) { Gold = gold; Touch(); }

    private readonly StatCatalog _stats = stats;
    private readonly TimeProvider _time = time;
    private long _lastSuccessfulSaveTimestamp = time.GetTimestamp();
    private long _inputWindowStart = time.GetTimestamp();
    private long _lastAttackTimestamp;
    private int _inputCount;
    private int _inputViolations;
    private readonly Dictionary<int, Cooldown> _cooldowns = [];     // SkillId -> 언제 시작한 얼마짜리 쿨다운인가
    private readonly Dictionary<byte, ActiveBuff> _buffs = [];      // 버프 종류마다 최대 한 개다

    // 능력치는 직업·레벨 기본값 + 장착 장비 합계다. 매번 다시 더하지 않고 바뀐 순간에만 다시 계산한다.
    private bool _statsDirty = true;
    private bool _hpRestored;
    private ClassStatData _base = StatCatalog.Fallback;
    private int _maxHp;
    private int _attack;
    private int _defence;
    private int _hp = runtime.Hp;

    private readonly record struct Cooldown(long StartedAt, TimeSpan Duration);
    private readonly record struct ActiveBuff(int SkillId, int Value, long StartedAt, TimeSpan Duration);

    public int MaxHp { get { EnsureStats(); return _maxHp; } }

    /// <summary>공격력 버프까지 반영한 최종 공격력.</summary>
    public int Attack { get { EnsureStats(); return _attack + _attack * BuffValue(SkillBuffKind.AttackPower) / 100; } }
    public int Defence { get { EnsureStats(); return _defence; } }
    /// <summary>표가 어떻게 들어오든 한 틱 걸음이 벽 두께를 넘지 않도록 묶는다(표 검증이 먼저 막는다).</summary>
    public float MoveSpeed { get { EnsureStats(); return Math.Clamp(_base.MoveSpeed, 0f, MovementLimits.MaxSpeedPerSecond); } }
    /// <summary>이동 속도 버프까지 반영한 초당 이동 거리. 서버의 이동 계산과 클라이언트 예측이 같은 값을 쓰도록 EntityDelta 로 알린다.</summary>
    public float EffectiveMoveSpeed => MoveSpeed * (1f + BuffValue(SkillBuffKind.MoveSpeed) / 100f);
    public float AttackRange { get { EnsureStats(); return _base.AttackRange; } }

    public int Hp
    {
        get
        {
            EnsureStats();
            return Math.Clamp(_hp, 0, _maxHp);
        }
    }

    public long NeedExp => _stats.NeedExp(Level);

    private void EnsureStats()
    {
        if (!_statsDirty) return;
        _statsDirty = false;
        _base = _stats.For(Appearance.ClassCode, Level);
        var equipped = Equipment.Equipped.Where(slot => slot.CharacterItemId != 0).Select(slot => slot.CharacterItemId).ToHashSet();
        var items = Equipment.Items.Where(item => equipped.Contains(item.CharacterItemId)).ToArray();
        _maxHp = Math.Max(1, _base.MaxHp);
        _attack = _base.Attack + items.Sum(item => item.Attack);
        _defence = _base.Defence + items.Sum(item => item.Defence);
        if (_hpRestored) return;
        _hpRestored = true;
        // 저장된 HP가 0 이하인데 살아 있다면 아직 한 번도 저장한 적이 없는 캐릭터다. 최대치로 채운다.
        // 최대 HP는 능력치 표에서 오므로 표를 읽은 지금이 이 판단을 할 수 있는 첫 시점이다.
        if (_hp <= 0 && !Dead) _hp = _maxHp;
    }

    public bool SetInput(MoveInput input, long timestamp)
    {
        if (Dead || MovementBlocked || Transferring || input.DirectionX is < -1 or > 1 || input.DirectionY is < -1 or > 1 || input.Sequence <= LastInputSequence) return false;
        if (_time.GetElapsedTime(_inputWindowStart, timestamp) >= InputWindow) { _inputWindowStart = timestamp; _inputCount = 0; }
        if (++_inputCount > MaxInputsPerSecond)
        {
            if (++_inputViolations >= 3) MovementBlocked = true;
            return false;
        }
        LastInputSequence = input.Sequence; DirectionX = input.DirectionX; DirectionY = input.DirectionY; LastInputTimestamp = timestamp;
        Facing = WorldCoordinate.EncodeFacing(input.DirectionX, input.DirectionY, Facing);
        Anomalies.RecordInput(timestamp);
        return true;
    }

    public void MoveTo(float x, float y) { X = x; Y = y; Dirty = true; }

    /// <summary>위치를 뺀 상태가 바뀌었다고 알린다. 이 값이 오른 세션에만 delta에 상태 묶음이 실린다.</summary>
    private void Touch() => SnapshotVersion++;

    /// <summary>실제로 깎인 HP를 돌려준다. 이 피해로 죽었으면 <paramref name="died"/>가 true다.</summary>
    public int ApplyDamage(int damage, long nowUnixMs, out bool died)
    {
        died = false;
        if (Dead) return 0;
        // 방어 버프는 받는 피해를 백분율로 줄이지만 최소 1은 들어간다.
        var reduced = CombatFormula.Reduce(damage, BuffValue(SkillBuffKind.Defense));
        var dealt = Math.Min(Hp, reduced);
        _hp = Hp - dealt;
        Touch();
        if (_hp > 0) return dealt;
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
        if (Dead) return 0;
        var healed = Math.Clamp(amount, 0, MaxHp - Hp);
        _hp = Hp + healed;
        if (healed > 0) Touch();
        return healed;
    }

    /// <summary>부활을 받아 줄 수 있는 시각인지. 죽은 뒤 <paramref name="wait"/>가 지나야 한다.</summary>
    public bool ReviveReady(TimeSpan wait, long nowUnixMs) => Dead && nowUnixMs - DeadAtUnixMs >= (long)wait.TotalMilliseconds;

    public int ReviveRemainMs(TimeSpan wait, long nowUnixMs) => Dead ? (int)Math.Max(0, (long)wait.TotalMilliseconds - (nowUnixMs - DeadAtUnixMs)) : 0;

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
        foreach (var skillId in reward.LearnedSkillIds) _learnedSkills.Add(skillId);
        Touch();
        if (!leveled) return;
        _statsDirty = true;
        if (!Dead) _hp = MaxHp;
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
        return _lastAttackTimestamp == 0 || _time.GetElapsedTime(_lastAttackTimestamp, timestamp) >= TimeSpan.FromMilliseconds(_base.AttackCooldownMs);
    }

    public long AttackSequence { get; private set; }

    public void StartAttackCooldown(long timestamp)
    {
        _lastAttackTimestamp = timestamp;
        AttackSequence++;
        Touch();
    }
    public int AttackCooldownMs { get { EnsureStats(); return _base.AttackCooldownMs; } }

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
        foreach (var kind in _buffs.Where(buff => Remaining(buff.Value, timestamp) <= TimeSpan.Zero).Select(buff => buff.Key).ToArray())
        {
            _buffs.Remove(kind);
            Touch();
        }
    }

    private TimeSpan Remaining(ActiveBuff buff, long timestamp) => buff.Duration - _time.GetElapsedTime(buff.StartedAt, timestamp);

    /// <summary>버프가 올려 주는 값(%). 걸려 있지 않으면 0이다.</summary>
    public int BuffValue(SkillBuffKind kind) => _buffs.TryGetValue((byte)kind, out var buff) ? buff.Value : 0;

    public bool TryBeginSave(out PlayerSave save)
    {
        save = default!;
        if (Saving) return false;
        Saving = true;
        UrgentSavePending = false;
        save = CreateSave();
        return true;
    }

    /// <summary>진행 중인 저장이 끝난 뒤 한 번 더 저장해야 하는 사건 상태인가.</summary>
    public bool UrgentSavePending { get; private set; }

    public void RequestUrgentSave() => UrgentSavePending = true;

    public bool IsSaveDue(long timestamp) => _time.GetElapsedTime(_saveAnchorTimestamp, timestamp) >= _saveDelay;

    public void ScheduleSave(long timestamp, TimeSpan delay)
    {
        _saveAnchorTimestamp = timestamp;
        _saveDelay = delay;
    }

    /// <summary>
    /// 첫 저장까지의 간격을 캐릭터 번호로 정한다. 연속 번호가 뭉치지 않도록 곱셈 해시를 쓴다.
    /// </summary>
    public static TimeSpan SaveOffset(long characterId, TimeSpan interval)
    {
        var intervalMilliseconds = (ulong)interval.TotalMilliseconds;
        var spread = ((ulong)characterId * 2654435761UL) % intervalMilliseconds;
        return TimeSpan.FromMilliseconds(spread);
    }

    /// <summary>
    /// 보냈지만 DB에 반영됐는지 모르는 저장(응답 유실·시간 초과). 다음 저장 전에 <b>같은 RequestId·같은 내용으로</b> 먼저 다시 보낸다 —
    /// 반영됐다면 영수증이 첫 결과(새 버전)를 돌려주어 <see cref="StateVersion"/>을 따라잡고, 반영되지 않았다면 이제 반영된다.
    /// 새 RequestId로 새 저장을 보내면 이미 오른 DB 버전과 어긋나 영구 VersionConflict가 된다.
    /// </summary>
    public PlayerSave? UnconfirmedSave { get; private set; }

    public void RememberUnconfirmedSave(PlayerSave save) => UnconfirmedSave = save;

    /// <summary>다시 보낸 저장이 확정되어 DB의 버전을 받아들인다. 진행 중인 저장 표시(<see cref="Saving"/>)는 건드리지 않는다.</summary>
    public void AdoptSavedVersion(RuntimeData runtimeData)
    {
        StateVersion = runtimeData.StateVersion;
        UnconfirmedSave = null;
    }

    /// <summary>다시 보낸 저장이 확정적으로 거절됐다(예: 버전 충돌). 더 보낼 이유가 없다.</summary>
    public void DropUnconfirmedSave() => UnconfirmedSave = null;

    public void Saved(RuntimeData runtimeData, PlayerSave saved)
    {
        UnconfirmedSave = null;
        StateVersion = runtimeData.StateVersion;
        if (X == saved.X && Y == saved.Y && MapId == saved.MapId && Hp == saved.Hp && DeadAtUnixMs == saved.DeadAtUnixMs) Dirty = false;
        Saving = false;
        _lastSuccessfulSaveTimestamp = _time.GetTimestamp();
    }

    public void SaveFailed() { Saving = false; if (_time.GetElapsedTime(_lastSuccessfulSaveTimestamp) >= SaveFailureLimit) MovementBlocked = true; }

    public void ChangeEquipment(EquipmentStateData equipment)
    {
        Equipment = equipment;
        Gold = equipment.Gold;
        _statsDirty = true;
        Touch();
    }

    public bool BeginTransfer() { if (Transferring) return false; Transferring = true; return true; }
    public void CancelTransfer() => Transferring = false;

    /// <summary>전이가 취소된 직후 포털 위에서 곧바로 다시 시작하지 않도록, 이 시각(Stopwatch 틱) 전에는 포털 전이를 시작하지 않는다.</summary>
    public long PortalRetryNotBefore { get; set; }

    /// <summary>
    /// DBWorker 의 쓰기 임대(writer lease)를 쥔 주인 이름.
    ///
    /// <b>Gateway 이름을 넣지 않는다</b>. 이 임대를 쥔 것은 캐릭터를 들고 있는 Field 이지 Gateway 가
    /// 아니고, Gateway 는 무중단 교체 중에 바뀔 수 있다. 이름에 그 값을 섞으면 주인이 바뀐 순간
    /// 저장이 전부 "남의 것"으로 거절된다 — 그 증상은 퇴장할 때 캐릭터가 저장되지 않는 것이다.
    /// 입장 번호(AdmissionId)는 그 입장이 끝날 때까지 바뀌지 않으므로 이름의 재료로 알맞다.
    /// </summary>
    public static string OwnerIdOf(string admissionId) => $"field:{admissionId}";

    /// <summary>월드 상태를 한 묶음으로 읽으므로 게임 루프 스레드에서만 부른다.</summary>
    public PlayerSave CreateSave(int mapId, float x, float y) => new(Admission.WorldId, Admission.CharacterId, OwnerIdOf(Admission.AdmissionId), OwnerEpoch, StateVersion, mapId, x, y, Hp, DeadAtUnixMs, Guid.NewGuid().ToString("N"));
    public PlayerSave CreateSave() => CreateSave(MapId, X, Y);

    public EquipmentSaveRequest CreateEquipmentSave(ChangeEquipmentRequest request) => new()
    {
        WorldId = Admission.WorldId,
        CharacterId = Admission.CharacterId,
        CommandId = request.CommandId,
        OwnerId = OwnerIdOf(Admission.AdmissionId),
        OwnerEpoch = OwnerEpoch,
        Slot = request.Slot,
        CharacterItemId = request.CharacterItemId,
        ExpectedVersion = request.ExpectedVersion,
    };

    public string OwnerId => OwnerIdOf(Admission.AdmissionId);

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
        .Select(buff => new PlayerBuffData { SkillId = buff.Value.SkillId, BuffKind = buff.Key, Value = buff.Value.Value, RemainMs = (int)Math.Max(0, Remaining(buff.Value, timestamp).TotalMilliseconds) })
        .ToArray();
}
