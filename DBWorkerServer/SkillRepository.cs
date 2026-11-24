using Microsoft.Extensions.Logging.Abstractions;
using SharedObservability;
using SharedPersistence;
using SharedProtocol;

namespace DBWorkerServer;

/// <summary>
/// Master DB의 Skill 표를 그대로 읽어 온다. 스킬 규칙은 코드가 아니라 이 표의 값이므로
/// 행을 추가하면 새 스킬이 생기고 값을 바꾸면 다른 스킬이 된다.
/// </summary>
public sealed class SkillRepository(IRelationalConnectionFactory connections, IDatabaseDialect dialect,
    ILogger<SkillRepository>? logger = null, DbWorkerMetrics? metrics = null)
{
    private readonly ILogger _logger = logger ?? NullLogger<SkillRepository>.Instance;

    private static readonly string[] SqlIdentifiers =
    [
        "RequiredLevel", "CooldownMs", "DurationMs", "RangePixels", "BuffValue", "ClassCode",
        "BuffKind", "SkillId", "Enabled", "Target", "Power", "Skill", "Name", "Kind"
    ];

    public async Task<CharacterServiceResponse<SkillCatalogData>> ListAsync(CancellationToken token)
    {
        try
        {
            await using var connection = await connections.OpenReadAsync("Master", token);
            await using var command = connection.CreateCommand();
            command.CommandText = SqlIdentifierQuoter.Quote(
                "SELECT SkillId,Name,ClassCode,Kind,Target,Power,RangePixels,CooldownMs,DurationMs,BuffKind,BuffValue,RequiredLevel"
                + " FROM Skill WHERE Enabled=1 ORDER BY SkillId", dialect, SqlIdentifiers);

            await using var reader = await command.ExecuteReaderAsync(token);
            var data = new SkillCatalogData();
            while (await reader.ReadAsync(token))
            {
                data.Skills.Add(new SkillData
                {
                    SkillId = Convert.ToInt32(reader.GetValue(0)),
                    Name = reader.GetString(1),
                    ClassCode = Convert.ToByte(reader.GetValue(2)),
                    Kind = Convert.ToByte(reader.GetValue(3)),
                    Target = Convert.ToByte(reader.GetValue(4)),
                    Power = Convert.ToInt32(reader.GetValue(5)),
                    Range = Convert.ToSingle(reader.GetValue(6)),
                    CooldownMs = Convert.ToInt32(reader.GetValue(7)),
                    DurationMs = Convert.ToInt32(reader.GetValue(8)),
                    BuffKind = Convert.ToByte(reader.GetValue(9)),
                    BuffValue = Convert.ToInt32(reader.GetValue(10)),
                    RequiredLevel = Convert.ToInt32(reader.GetValue(11)),
                });
            }

            return new() { Result = 0, Data = data };
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            var kind = dialect.Classify(exception);
            metrics?.DatabaseError("skill", kind);
            if (LogThrottle.Shared.TryPass($"db:SkillRepository:List:{kind}", out var suppressed))
            {
                _logger.LogError(exception, "[SkillRepository.List] Database exception. Kind: {Kind} Suppressed: {Suppressed}",
                    kind, suppressed);
            }

            return new() { Result = (int)CharacterServiceResult.DatabaseFailure };
        }
    }
}
