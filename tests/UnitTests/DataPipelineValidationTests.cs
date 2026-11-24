using System.Text;
using DataPipeline;
using Xunit;

namespace UnitTests;

/// <summary>기획 CSV의 잘못된 값이 DB에 닿기 전에 걸러지는지 본다. 걸러지지 않으면 서버가 표를 통째로 못 읽거나 조용히 틀린 값으로 돈다.</summary>
public sealed class DataPipelineValidationTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "datapipeline-" + Guid.NewGuid().ToString("N"));

    public DataPipelineValidationTests()
    {
        var source = new DirectoryInfo(AppContext.BaseDirectory);
        while (source is not null && !Directory.Exists(Path.Combine(source.FullName, "data", "master")))
        {
            source = source.Parent;
        }

        Assert.NotNull(source);

        foreach (var kind in new[] { "master", "game" })
        {
            Directory.CreateDirectory(Path.Combine(_directory, kind));
            foreach (var file in Directory.GetFiles(Path.Combine(source.FullName, "data", kind)))
            {
                File.Copy(file, Path.Combine(_directory, kind, Path.GetFileName(file)));
            }
        }
    }

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private IReadOnlyList<string> Errors(bool validate = true)
    {
        var report = new ValidationReport();
        var data = GameDataSet.Load(_directory, report);

        if (validate && !report.HasErrors)
        {
            data.Validate(report);
        }

        return report.Errors;
    }

    private void Append(string relativePath, string line)
        => File.AppendAllText(Path.Combine(_directory, relativePath), line + Environment.NewLine);

    [Fact]
    public void 실제_자료는_오류가_없다()
        => Assert.Empty(Errors());

    [Fact]
    public void 직업_번호가_범위_밖이면_그_줄을_가리키며_거절한다()
    {
        Append("master/class_stat.csv", "300,1,100,10,5,240.0,80.0,600");

        var error = Assert.Single(Errors());
        Assert.Contains("class_stat.csv:", error);
        Assert.Contains("ClassCode", error);
    }

    [Fact]
    public void 걸음이_벽보다_커지는_이동_속도는_직업_표와_NPC_배치에서_거절한다()
    {
        File.WriteAllText(Path.Combine(_directory, "master", "class_stat.csv"),
            "ClassCode,Level,MaxHp,Attack,Defence,MoveSpeed,AttackRange,AttackCooldownMs\n0,1,100,10,5,9999,80,600\n");
        Append("game/npc_spawn.csv", "1,9001,1,1,320,640,384,640,9999");

        var errors = Errors();

        Assert.Contains(errors, error => error.StartsWith("class_stat.csv:2") && error.Contains("MoveSpeed"));
        Assert.Contains(errors, error => error.StartsWith("npc_spawn.csv:") && error.Contains("MoveSpeed"));
    }

    [Fact]
    public void 복합_키가_겹치면_뒤_줄이_조용히_덮지_못하고_오류가_난다()
    {
        Append("master/npc_drop.csv", "1,3001,10");
        Append("master/class_stat.csv", "0,1,100,10,5,240.0,80.0,600");

        var errors = Errors();

        Assert.Contains(errors, error => error.StartsWith("npc_drop.csv:") && error.Contains("겹친다"));
        Assert.Contains(errors, error => error.StartsWith("class_stat.csv:") && error.Contains("겹친다"));
    }

    [Fact]
    public void UTF8이_아닌_CSV는_깨진_이름으로_들어가지_않고_거절한다()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        File.WriteAllText(Path.Combine(_directory, "master", "npc_type.csv"),
            "NpcTypeId,Name,MaxHp,Attack,Defence,ExpReward,GoldReward,RespawnMs,AttackCooldownMs\n1,슬라임,30,5,1,25,3,5000,1000\n",
            Encoding.GetEncoding(949));

        var error = Assert.Single(Errors(validate: false));

        Assert.Contains("npc_type.csv", error);
        Assert.Contains("UTF-8", error);
    }

    [Fact]
    public void 헤더_오타_하나는_오류_한_건이다()
    {
        var path = Path.Combine(_directory, "master", "npc_drop.csv");
        File.WriteAllText(path, File.ReadAllText(path).Replace("Permille", "Permile"));

        var error = Assert.Single(Errors());

        Assert.Contains("Permille", error);
    }
}
