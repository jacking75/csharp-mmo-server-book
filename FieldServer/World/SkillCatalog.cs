using SharedProtocol;

namespace FieldServer.World;

/// <summary>
/// Master DB에서 읽어 온 스킬 정의를 담는다. Field가 시작할 때 한 번 읽고 그대로 사용하므로
/// DB의 값을 바꾸거나 행을 추가하면 Field를 다시 시작할 때 반영된다.
/// </summary>
public sealed class SkillCatalog
{
    private volatile IReadOnlyDictionary<int, SkillData> _skills = new Dictionary<int, SkillData>();

    public bool Loaded { get; private set; }

    public void Load(IEnumerable<SkillData> skills)
    {
        _skills = skills.ToDictionary(skill => skill.SkillId);
        Loaded = true;
    }

    public bool TryGet(int skillId, out SkillData skill) => _skills.TryGetValue(skillId, out skill!);

    /// <summary>해당 직업·레벨이 쓸 수 있는 스킬을 SkillId 순으로 돌려준다.</summary>
    public SkillData[] For(byte classCode, int level)
        => _skills.Values.Where(skill => skill.Allows(classCode, level)).OrderBy(skill => skill.SkillId).ToArray();

    /// <summary>이 직업이 배울 수 있는 스킬과 그 레벨 조건. 레벨업으로 새로 배울 스킬을 고를 때 쓴다.</summary>
    public IEnumerable<(int SkillId, int RequiredLevel)> ForClass(byte classCode)
        => _skills.Values.Where(skill => skill.ClassCode == SkillData.AllClasses || skill.ClassCode == classCode)
            .Select(skill => (skill.SkillId, skill.RequiredLevel));

    /// <summary>이 캐릭터가 실제로 습득한 스킬만 돌려준다. 직업·레벨 조건만으로는 쓸 수 없다.</summary>
    public SkillData[] Learned(IReadOnlyCollection<int> learnedSkillIds)
        => _skills.Values.Where(skill => learnedSkillIds.Contains(skill.SkillId)).OrderBy(skill => skill.SkillId).ToArray();
}
