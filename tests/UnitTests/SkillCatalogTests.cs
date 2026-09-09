using FieldServer.World;
using SharedProtocol;
using Xunit;

namespace UnitTests;

/// <summary>어떤 스킬을 쓸 수 있는지는 코드가 아니라 Master DB의 자료가 정한다. 필터와 정렬만 확인한다.</summary>
public class SkillCatalogTests
{
    private static SkillData Skill(int skillId, byte classCode, int requiredLevel) => new()
    {
        SkillId = skillId,
        Name = $"스킬{skillId}",
        ClassCode = classCode,
        RequiredLevel = requiredLevel,
        Power = skillId,
    };

    [Fact]
    public void Allows_모든_직업_스킬은_직업과_무관하게_허용한다()
    {
        var skill = Skill(1, SkillData.AllClasses, requiredLevel: 1);

        Assert.True(skill.Allows(0, 1));
        Assert.True(skill.Allows(9, 1));
    }

    [Fact]
    public void Allows_직업이_같아도_요구_레벨보다_낮으면_거절한다()
    {
        var skill = Skill(1, classCode: 1, requiredLevel: 5);

        Assert.False(skill.Allows(1, 4));
        Assert.True(skill.Allows(1, 5));
        Assert.False(skill.Allows(0, 5));
    }

    [Fact]
    public void For_직업과_레벨에_맞는_스킬만_돌려준다()
    {
        var catalog = new SkillCatalog();
        catalog.Load([Skill(1, 0, 1), Skill(2, SkillData.AllClasses, 1), Skill(3, 1, 5)]);

        Assert.True(catalog.Loaded);
        Assert.Equal(new[] { 1, 2 }, catalog.For(0, 1).Select(skill => skill.SkillId).ToArray());
        Assert.Equal(new[] { 2 }, catalog.For(1, 1).Select(skill => skill.SkillId).ToArray());
        Assert.Equal(new[] { 2, 3 }, catalog.For(1, 5).Select(skill => skill.SkillId).ToArray());
    }

    [Fact]
    public void TryGet_적재한_정의를_그대로_돌려준다()
    {
        var catalog = new SkillCatalog();
        catalog.Load([Skill(7, 0, 1)]);

        Assert.True(catalog.TryGet(7, out var found));
        Assert.Equal(7, found.Power);
        Assert.False(catalog.TryGet(8, out _));
    }

    [Fact]
    public void For_SkillId_오름차순으로_돌려준다()
    {
        var catalog = new SkillCatalog();
        catalog.Load([Skill(30, 0, 1), Skill(10, 0, 1), Skill(20, 0, 1)]);

        Assert.Equal(new[] { 10, 20, 30 }, catalog.For(0, 1).Select(skill => skill.SkillId).ToArray());
    }
}
