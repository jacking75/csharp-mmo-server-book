namespace SharedWorld;

/// <summary>
/// 경험치·레벨·스킬 습득 규칙. Field는 보상을 DB 응답 전에 메모리에 먼저 반영하고, DBWorker는 같은 보상을 DB에 쓴다.
/// 두 쪽이 다른 계산을 하면 메모리와 DB가 갈라지므로 규칙을 이 한 곳에 둔다.
/// </summary>
public static class Progression
{
    /// <summary>
    /// 경험치가 여러 레벨을 한 번에 넘길 수 있으므로 더 넘지 못할 때까지 반복한다.
    /// <paramref name="needExp"/>가 0 이하를 돌려주는 레벨이 최고 레벨이다.
    /// </summary>
    public static (int Level, long Exp) LevelUp(Func<int, long> needExp, int level, long exp)
    {
        for (var need = needExp(level); need > 0 && exp >= need; need = needExp(level))
        {
            exp -= need;
            level++;
        }

        return (level, exp);
    }

    /// <summary><paramref name="startLevel"/>을 넘어 <paramref name="level"/>까지 오르며 새로 조건을 만족한 스킬. 스킬 번호 순이다.</summary>
    public static List<int> UnlockedSkills(IEnumerable<(int SkillId, int RequiredLevel)> classSkills, int startLevel, int level)
        => [.. classSkills.Where(skill => skill.RequiredLevel > startLevel && skill.RequiredLevel <= level)
            .Select(skill => skill.SkillId).OrderBy(skillId => skillId)];
}
