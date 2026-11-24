using SharedProtocol;

namespace FieldServer.World;

// ---- 재화·성장·가방 ----------------------------------------------------------------------
//
// 처치 보상·장비 교체·버리기·상점 매매는 DB 응답을 기다리지 않고 메모리에 먼저 반영한다. 기다리면 몬스터를 잡고도
// 경험치가 수십 ms 뒤에 오르고, 장비를 바꿔도 한 박자 늦게 바뀐다.
//
// 그래서 두 벌을 든다.
//   * 확인된 상태 — DB가 반영했다고 알려 온 변경까지만 적용한 것.
//   * 보이는 상태 — 확인된 상태 위에 아직 결과를 모르는 변경(_pending)을 들어온 순서대로 얹은 것. 클라이언트에 보이고 판정에 쓰는 값이다.
// DB가 거절하면 그 변경만 _pending에서 빼고 보이는 상태를 다시 만든다. 그 사이에 들어온 다른 변경은 지워지지 않는다 —
// 요청 전 값을 저장해 두었다가 덮어쓰는 방식이었다면 지워졌을 것이다.
public sealed partial class PlayerState
{
    private EconomyState _confirmed = InitialEconomy(admission, runtime);
    private EconomyState _visible = InitialEconomy(admission, runtime);
    private readonly List<PendingEconomy> _pending = [];
    private EquipmentStateData? _equipmentView;
    // 이 입장에서 받은 명령 번호. 클라이언트가 같은 번호를 다시 보내면 메모리에 두 번 반영하지 않는다(DB는 영수증이 막는다).
    private readonly HashSet<string> _commandIds = [];
    private readonly Queue<string> _commandIdOrder = new();
    private const int RememberedCommandIds = 256;

    /// <summary>아직 DB 결과를 모르는 변경. <see cref="Foreign"/>이면 다른 캐릭터의 요청이 결과를 정한다(파티 경험치).</summary>
    private sealed record PendingEconomy(string Id, EconomyChange Change, bool Foreign);

    public int Level => _visible.Level;
    public long Exp => _visible.Exp;
    public long Gold => _visible.Gold;
    public PlayerAppearance Appearance => _visible.Appearance;
    public EquipmentStateData Equipment => _equipmentView ??= _visible.ToEquipment(Admission.CharacterId);
    public bool HasLearned(int skillId) => _visible.LearnedSkills.Contains(skillId);
    public IReadOnlyCollection<int> LearnedSkills => _visible.LearnedSkills;

    /// <summary>보이는 상태. 새 변경의 내용을 정할 때(예: 드롭을 어느 칸에 쌓을지) 사본을 떠서 쓴다. 직접 바꾸면 안 된다.</summary>
    public EconomyState VisibleEconomy => _visible;

    /// <summary>아직 DB 결과를 모르는 변경이 있는가. 퇴장·맵 이동은 이것이 비기를 기다린다.</summary>
    public bool HasPendingEconomy => _pending.Count > 0;

    /// <summary>처음 보는 명령 번호면 기억하고 true. 최근 것만 기억한다 — 다시 보내기는 보통 곧바로 오기 때문이다.</summary>
    public bool RememberCommand(string commandId)
    {
        if (!_commandIds.Add(commandId))
        {
            return false;
        }

        _commandIdOrder.Enqueue(commandId);
        if (_commandIdOrder.Count > RememberedCommandIds)
        {
            _commandIds.Remove(_commandIdOrder.Dequeue());
        }

        return true;
    }

    /// <summary>
    /// 변경을 보이는 상태에 먼저 반영한다. 성립하지 않으면 아무것도 바꾸지 않고 false다.
    /// <paramref name="foreign"/>은 이 캐릭터가 아니라 다른 캐릭터의 DB 요청에 실려 가는 변경이다.
    /// </summary>
    public bool TryBeginEconomy(string id, EconomyChange change, EconomyRules rules, bool foreign = false)
    {
        var next = _visible.Clone();
        if (!change.TryApply(next, rules))
        {
            return false;
        }

        _pending.Add(new PendingEconomy(id, change, foreign));
        Show(next);
        return true;
    }

    /// <summary>
    /// DB가 반영했다. 확인된 상태에도 같은 변경을 적용한다. 확인된 상태에서 성립하지 않으면 false — 메모리와 DB가 어긋났다는 뜻이고,
    /// 호출자는 DB에서 다시 읽어 맞춘다. 남은 변경 중 이제 성립하지 않는 것의 번호를 <paramref name="invalid"/>로 돌려준다.
    /// </summary>
    public bool ConfirmEconomy(string id, EconomyRules rules, out List<string> invalid)
    {
        var index = _pending.FindIndex(pending => pending.Id == id);
        if (index < 0)
        {
            invalid = [];
            return true;
        }

        var change = _pending[index].Change;
        _pending.RemoveAt(index);
        var next = _confirmed.Clone();
        var applied = change.TryApply(next, rules);
        if (applied)
        {
            _confirmed = next;
        }

        invalid = Rebuild(rules);
        return applied;
    }

    /// <summary>DB가 거절했다. 그 변경만 빼고 보이는 상태를 다시 만든다. 남은 변경 중 이제 성립하지 않는 것의 번호를 돌려준다.</summary>
    public List<string> RevertEconomy(string id, EconomyRules rules)
    {
        _pending.RemoveAll(pending => pending.Id == id);
        return Rebuild(rules);
    }

    /// <summary>
    /// DB에서 다시 읽은 가방·장착·골드를 확인된 상태로 삼는다. 우편·거래·GM 지급처럼 DB가 먼저 바꾼 뒤, 또는 메모리와 DB가
    /// 어긋났을 때 부른다. 이 캐릭터의 DB 요청이 하나도 떠 있지 않을 때 읽은 값이어야 한다.
    /// </summary>
    public List<string> ResetConfirmedInventory(EquipmentStateData loaded, EconomyRules rules)
    {
        _confirmed.SetInventory(loaded);
        return Rebuild(rules);
    }

    /// <summary>DB가 먼저 준 경험치(퀘스트 완료)와 그때 배운 스킬을 확인된 상태에 더한다.</summary>
    public List<string> ConfirmExpGain(long exp, IEnumerable<int> learnedSkills, EconomyRules rules)
    {
        _confirmed.GainExp(exp, rules);
        _confirmed.LearnedSkills.UnionWith(learnedSkills);
        return Rebuild(rules);
    }

    /// <summary>DB가 알려 온 가방·장착·골드가 확인된 상태와 같은가.</summary>
    public bool ConfirmedInventoryMatches(EquipmentStateData committed) => _confirmed.InventoryMatches(committed);

    /// <summary>
    /// DB가 알려 온 골드·가방이 확인된 상태와 다르면 DB를 따른다. 다르면 true. 이 캐릭터의 DB 요청은 한 번에 하나씩 순서대로
    /// 나가므로, 방금 끝난 요청의 응답 값은 확인된 상태와 같아야 한다. 다르다면 어딘가에서 어긋난 것이다.
    /// </summary>
    public bool AdoptConfirmedGold(long gold, EconomyRules rules, out List<string> invalid)
    {
        if (_confirmed.Gold == gold)
        {
            invalid = [];
            return false;
        }

        _confirmed.Gold = gold;
        invalid = Rebuild(rules);
        return true;
    }

    /// <summary>
    /// DB가 알려 온 레벨·경험치를 따른다. 다른 캐릭터의 처치로 받는 파티 경험치가 결과를 기다리는 중이면 DB 값에 그것이 섞여
    /// 있을 수 있으므로 따르지 않는다. 따랐고 값이 달랐으면 true.
    /// </summary>
    public bool AdoptConfirmedProgress(int level, long exp, EconomyRules rules, out List<string> invalid)
    {
        if (_pending.Any(pending => pending.Foreign) || (_confirmed.Level == level && _confirmed.Exp == exp))
        {
            invalid = [];
            return false;
        }

        _confirmed.Level = level;
        _confirmed.Exp = exp;
        invalid = Rebuild(rules);
        return true;
    }

    /// <summary>확인된 상태 위에 남은 변경을 다시 얹는다. 성립하지 않는 변경은 건너뛰고(빼지는 않는다) 그 번호를 돌려준다.</summary>
    private List<string> Rebuild(EconomyRules rules)
    {
        var next = _confirmed.Clone();
        var invalid = new List<string>();
        foreach (var pending in _pending)
        {
            var draft = next.Clone();
            if (pending.Change.TryApply(draft, rules))
            {
                next = draft;
            }
            else
            {
                invalid.Add(pending.Id);
            }
        }

        Show(next);
        return invalid;
    }

    // 레벨이 오르면 최대 HP가 오르고 가득 채운다. 되돌려서 내려가면 HP는 새 최대치 아래로 잘린다(Hp 읽기가 자른다).
    private void Show(EconomyState next)
    {
        var leveledUp = next.Level > _visible.Level;
        _visible = next;
        _equipmentView = null;
        _statsDirty = true;
        Touch();
        if (leveledUp && !Dead)
        {
            _hp = MaxHp;
        }
    }

    private static EconomyState InitialEconomy(FieldJoinRequest admission, RuntimeData runtime)
    {
        var state = EconomyState.From(Math.Max(1, runtime.Level), runtime.Exp, runtime.LearnedSkillIds,
            runtime.Equipment ?? new EquipmentStateData { CharacterId = admission.CharacterId });
        state.Gold = runtime.Gold;
        return state;
    }
}
