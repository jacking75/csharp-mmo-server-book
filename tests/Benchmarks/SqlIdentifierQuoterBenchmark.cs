using System.Text.RegularExpressions;
using BenchmarkDotNet.Attributes;
using DBWorkerServer;
using SharedPersistence;

namespace Benchmarks;

/// <summary>
/// DbCommand 를 만들 때마다 도는 식별자 치환의 비용(X04).
///
/// <see cref="Previous"/> 는 고치기 전 구현을 그대로 옮긴 것이다. 비교 대상이 없으면
/// "빨라졌다"가 감상이 되므로 남겨 둔다.
/// </summary>
[MemoryDiagnoser]
public class SqlIdentifierQuoterBenchmark
{
    // CharacterRepository 가 실제로 쓰는 묶음과 같은 크기(66개)다.
    private static readonly string[] Identifiers =
    [
        "CharacterRuntime", "CharacterEquipment", "OperationReceipt", "CharacterBasicLook", "CharacterItem", "CharacterLook",
        "CharacterInfo", "Character", "LeaseExpiresAtUnixMs", "CompletedAtUnixMs", "HashedPassword",
        "CharacterItemId", "CharacterId", "ExpectedVersion", "StateVersion", "OwnerEpoch", "OwnerId",
        "PayloadHash", "ResponseJson", "RequestId", "Operation", "AccountId", "Nickname", "ChannelNum",
        "IsStatus", "IsDelete", "PositionX", "PositionY", "MapId", "HairStyle", "Mustache", "Dress",
        "Pants", "Cloak", "Helmet", "Armor", "Exp", "Level", "Hp", "Mp", "LocationX", "LocationY",
        "Gold", "Code", "Type", "Status", "Eye", "BodyType", "ClassCode", "Slot", "Version",
        "Name", "LimitLevel", "ImageNumber", "Rarity", "EnhanceLevel", "Defence", "Attack",
        "Quantity", "MaxStack", "DeadAtUnixMs", "CharacterSkill", "SkillId", "SkillLevel",
        "LearnedAtUnixMs", "RequiredLevel", "Enabled", "Skill"
    ];

    private const string Sql =
        "SELECT CharacterItemId,Code,Quantity,EnhanceLevel FROM CharacterItem WHERE CharacterId=@id AND Status=0 ORDER BY CharacterItemId";

    private readonly IDatabaseDialect _dialect = new SqliteDatabaseDialect();

    [Benchmark(Baseline = true, Description = "고치기 전: 식별자마다 Regex.Replace")]
    public string Previous() => PreviousQuote(Sql, _dialect, Identifiers);

    [Benchmark(Description = "지금: 묶음당 정규식 하나 + 결과 캐시")]
    public string Current() => SqlIdentifierQuoter.Quote(Sql, _dialect, Identifiers);

    private static string PreviousQuote(string sql, IDatabaseDialect dialect, IReadOnlyList<string> identifiers)
    {
        foreach (var identifier in identifiers.OrderByDescending(value => value.Length))
        {
            sql = Regex.Replace(
                sql,
                $@"(?<![@\w]){Regex.Escape(identifier)}(?!\w)",
                dialect.QuoteIdentifier(identifier),
                RegexOptions.CultureInvariant);
        }

        return sql;
    }
}
