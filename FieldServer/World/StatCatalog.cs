using SharedProtocol;

namespace FieldServer.World;

/// <summary>
/// Master DB의 <c>ClassStat</c>·<c>LevelExp</c> 표를 그대로 담는다. Field가 시작할 때 한 번 읽는다.
/// 표의 값을 바꾸고 Field를 다시 시작하면 밸런스가 바뀐다 — 재컴파일이 필요 없다.
/// </summary>
public sealed class StatCatalog
{
    /// <summary>표를 읽지 못했을 때 쓰는 값. 없다고 전투를 멈추지 않고, 대신 로그와 readiness로 드러낸다.</summary>
    public static readonly ClassStatData Fallback = new()
    {
        MaxHp = 100, Attack = 10, Defence = 0, MoveSpeed = 240f, AttackRange = 80f, AttackCooldownMs = 600,
    };

    private volatile IReadOnlyDictionary<(byte ClassCode, int Level), ClassStatData> _stats =
        new Dictionary<(byte, int), ClassStatData>();
    private volatile IReadOnlyDictionary<int, long> _needExp = new Dictionary<int, long>();

    public bool Loaded { get; private set; }

    /// <summary>표에 있는 가장 높은 레벨. 여기서 경험치는 더 이상 쌓이지 않는다.</summary>
    public int MaxLevel { get; private set; } = 1;

    public void Load(IEnumerable<ClassStatData> stats, IEnumerable<LevelExpData> levels)
    {
        _stats = stats.ToDictionary(stat => (stat.ClassCode, stat.Level));
        _needExp = levels.ToDictionary(level => level.Level, level => level.NeedExp);
        MaxLevel = _needExp.Count == 0 ? 1 : _needExp.Keys.Max();
        Loaded = true;
    }

    /// <summary>이 직업·레벨의 기본 능력치. 표에 없으면 가장 가까운 낮은 레벨을, 그것도 없으면 기본값을 준다.</summary>
    public ClassStatData For(byte classCode, int level)
    {
        for (var candidate = Math.Max(1, level); candidate >= 1; candidate--)
        {
            if (_stats.TryGetValue((classCode, candidate), out var stat))
            {
                return stat;
            }
        }

        return Fallback;
    }

    /// <summary>이 레벨에서 다음 레벨로 가는 데 필요한 경험치. 최고 레벨이면 0이다.</summary>
    public long NeedExp(int level) => _needExp.TryGetValue(level, out var need) ? need : 0;
}
