using SharedProtocol;

namespace FieldServer.World;

/// <summary>
/// Master DB의 <c>NpcType</c>·<c>NpcDrop</c> 표를 담는다. NPC의 HP·공격·보상·리스폰 시간이 모두 여기서 온다.
/// 드롭 확률 판정도 서버에서만 한다 — 클라이언트는 결과만 통보받는다.
/// </summary>
public sealed class NpcTypeCatalog
{
    public static readonly NpcTypeData Fallback = new()
    {
        NpcTypeId = 0, Name = "Unknown", MaxHp = 30, Attack = 5, Defence = 0,
        ExpReward = 0, GoldReward = 0, RespawnMs = 5000, AttackCooldownMs = 1000,
    };

    private volatile IReadOnlyDictionary<int, NpcTypeData> _types = new Dictionary<int, NpcTypeData>();
    private volatile IReadOnlyDictionary<int, DropEntryData[]> _drops = new Dictionary<int, DropEntryData[]>();

    public bool Loaded { get; private set; }

    public void Load(IEnumerable<NpcTypeData> types, IEnumerable<DropEntryData> drops)
    {
        _types = types.ToDictionary(type => type.NpcTypeId);
        _drops = drops.GroupBy(drop => drop.NpcTypeId)
            .ToDictionary(group => group.Key, group => group.OrderBy(drop => drop.ItemCode).ToArray());
        Loaded = true;
    }

    public NpcTypeData For(int npcTypeId) => _types.TryGetValue(npcTypeId, out var type) ? type : Fallback;

    /// <summary>
    /// 드롭 표의 각 줄을 독립적으로 굴린다. 한 번의 처치에서 여러 종류가 같이 나올 수 있다.
    /// 보상 요청이 담을 수 있는 수(<see cref="CombatRewardRequest.MaxItemCodes"/>)를 넘게 나오면 무작위로 그 수만 남긴다.
    /// 넘는 채로 보내면 DBWorker가 요청 전체를 거절해 경험치·골드까지 잃기 때문이다. 표 순서대로 자르면 아이템 코드가 앞선 것만
    /// 남으므로 섞어서 고른다.
    /// </summary>
    public int[] RollDrops(int npcTypeId, Random random)
    {
        if (!_drops.TryGetValue(npcTypeId, out var entries))
        {
            return [];
        }

        var rolled = entries.Where(entry => random.Next(1000) < entry.Permille).Select(entry => entry.ItemCode).ToArray();
        if (rolled.Length <= CombatRewardRequest.MaxItemCodes)
        {
            return rolled;
        }

        random.Shuffle(rolled);
        return rolled[..CombatRewardRequest.MaxItemCodes];
    }
}
