using System.Data.Common;

using SharedPersistence;
using SharedProtocol;
using SharedWorld;

namespace DBWorkerServer;

// 퀘스트 완료: 완료 표시·보상 아이템·경험치·골드·스킬 습득을 한 트랜잭션으로 반영한다.
public sealed partial class QuestRepository
{
    public Task<CharacterServiceResponse<QuestCommandResultData>> CompleteAsync(QuestCommandRequestData request, CancellationToken token)
        => RetryDatabaseFailureAsync(() => CompleteAttemptAsync(request, token), token);

    private async Task<CharacterServiceResponse<QuestCommandResultData>> CompleteAttemptAsync(QuestCommandRequestData request,
        CancellationToken token)
    {
        if (!ValidCommand(request))
        {
            return Fail<QuestCommandResultData>(QuestResult.InvalidRequest, request.CommandId);
        }

        try
        {
            var definition = (await DefinitionsAsync(token)).FirstOrDefault(quest => quest.QuestId == request.QuestId);
            if (definition is null)
            {
                return Fail<QuestCommandResultData>(QuestResult.NotFound, request.CommandId);
            }

            var levels = await LevelCurveAsync(token);
            var skills = await new SkillRepository(connections, dialect).ListAsync(token);
            if (skills.Result != 0 || skills.Data is null)
            {
                return Fail<QuestCommandResultData>(QuestResult.Unavailable, request.CommandId);
            }

            var maxStack = definition.RewardItemCode > 0 ? await MaxStackAsync(definition.RewardItemCode, token) : 1;

            using var writeLease = await DatabaseWriteGate.EnterAsync(dialect.Provider, token);
            await using var connection = await connections.OpenAsync("Game", token);
            await using var transaction = await dialect.BeginWriteTransactionAsync(connection, token);

            var payloadHash = Hash(request);
            var existing = await ReceiptAsync<QuestCommandResultData>(
                connection, transaction, request.CommandId, "quest-complete", payloadHash, token);
            if (existing is not null)
            {
                return existing;
            }

            if (!await ReserveReceiptAsync(connection, transaction, request.CommandId, "quest-complete", payloadHash, token))
            {
                await transaction.RollbackAsync(token);
                return Fail<QuestCommandResultData>(QuestResult.Unavailable, request.CommandId);
            }

            var now = await dialect.GetDatabaseUnixMillisecondsAsync(connection, transaction, token);
            var character = await ReadOwnedCharacterOrRollbackAsync(connection, transaction, request, now, token);
            if (character is null)
            {
                return Fail<QuestCommandResultData>(QuestResult.Unavailable, request.CommandId);
            }

            var (level, exp, gold, classCode) = character;

            // 완료 표시를 조건부로 건다. 두 요청이 동시에 들어와도 여기서 하나만 통과한다.
            var completed = await ExecuteAsync(connection, transaction,
                "UPDATE CharacterQuest SET Status=2,CompletedAtUnixMs=@now WHERE CharacterId=@id AND QuestId=@quest AND Status=1", token,
                ("@now", now), ("@id", request.CharacterId), ("@quest", request.QuestId));
            if (completed != 1)
            {
                await transaction.RollbackAsync(token);
                return Fail<QuestCommandResultData>(QuestResult.NotCompletable, request.CommandId);
            }

            if (definition.RewardItemCode > 0
                && !await TryInsertRewardItemAsync(
                    connection, transaction, request.CharacterId, definition.RewardItemCode, maxStack, token))
            {
                await transaction.RollbackAsync(token);
                return Fail<QuestCommandResultData>(QuestResult.InventoryFull, request.CommandId);
            }

            exp += definition.RewardExp;
            if (!GoldMath.TryAdd(gold, definition.RewardGold, out gold))
            {
                await transaction.RollbackAsync(token);
                return Fail<QuestCommandResultData>(QuestResult.InvalidRequest, request.CommandId);
            }

            (level, exp) = Progression.LevelUp(next => levels.TryGetValue(next, out var need) ? need : 0, level, exp);

            await ExecuteAsync(connection, transaction,
                "UPDATE Character SET Exp=@exp,Level=@level,Gold=@gold WHERE CharacterId=@id", token,
                ("@exp", exp), ("@level", level), ("@gold", gold), ("@id", request.CharacterId));

            var learned = await LearnSkillsAsync(
                connection, transaction, request.CharacterId, skills.Data.Skills, level, classCode, now, token);

            var response = Ok(new QuestCommandResultData
            {
                QuestId = request.QuestId,
                Status = (int)QuestStatus.Rewarded,
                Progress = definition.TargetCount,
                ExpGained = definition.RewardExp,
                Level = level,
                Exp = exp,
                Gold = gold,
                RewardItemCode = definition.RewardItemCode,
                LearnedSkillIds = learned,
            }, request.CommandId);
            await CompleteReceiptAsync(connection, transaction, request.CommandId, response, token);
            await transaction.CommitAsync(token);

            gameLog?.Enqueue(new GameEventRecord
            {
                EventType = GameEventType.CurrencyChange,
                OccurredAtUnixMs = now,
                WorldId = options.WorldId,
                CharacterId = request.CharacterId,
                IntA = definition.RewardGold,
                IntB = gold,
                Detail = "quest",
            });
            return response;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            return FailFromDatabase<QuestCommandResultData>(exception, nameof(CompleteAsync), request.CommandId);
        }
    }

    /// <summary>
    /// writer lease를 쥔 소유자의 레벨·경험치·골드·직업을 잠금 읽기로 읽는다.
    /// 소유자가 아니면 읽기 도중에 트랜잭션을 되돌리고 null을 돌려준다.
    /// </summary>
    private async Task<QuestCharacter?> ReadOwnedCharacterOrRollbackAsync(DbConnection connection, DbTransaction transaction,
        QuestCommandRequestData request, long now, CancellationToken token)
    {
        await using var command = Command(connection, transaction,
            "SELECT Character.Level,Character.Exp,Character.Gold,Character.ClassCode"
            + " FROM Character JOIN CharacterRuntime ON Character.CharacterId=CharacterRuntime.CharacterId"
            + " WHERE Character.CharacterId=@id AND Character.IsDelete=0 AND CharacterRuntime.OwnerId=@owner"
            + " AND CharacterRuntime.OwnerEpoch=@epoch"
            + " AND CharacterRuntime.LeaseExpiresAtUnixMs>=@now"
            + (dialect.Provider == DatabaseProvider.Sqlite ? string.Empty : " FOR UPDATE"));
        Add(command, "@id", request.CharacterId);
        Add(command, "@owner", request.OwnerId);
        Add(command, "@epoch", request.OwnerEpoch);
        Add(command, "@now", now);

        await using var reader = await command.ExecuteReaderAsync(token);
        if (!await reader.ReadAsync(token))
        {
            await transaction.RollbackAsync(token);
            return null;
        }

        return new QuestCharacter(
            Level: Convert.ToInt32(reader.GetValue(0)),
            Exp: Convert.ToInt64(reader.GetValue(1)),
            Gold: Convert.ToInt64(reader.GetValue(2)),
            ClassCode: Convert.ToInt32(reader.GetValue(3)));
    }

    /// <summary>보상 아이템 한 개를 넣는다. 인벤토리에 자리가 없으면 false다.</summary>
    private async Task<bool> TryInsertRewardItemAsync(DbConnection connection, DbTransaction transaction,
        long characterId, int itemCode, int maxStack, CancellationToken token)
    {
        var owned = Convert.ToInt32(await ScalarAsync(connection, transaction,
            "SELECT COUNT(*) FROM CharacterItem WHERE CharacterId=@id AND Status=0", token, ("@id", characterId)));
        if (owned + 1 > options.InventoryCapacity)
        {
            return false;
        }

        var itemId = await ItemIdSequence.ReserveAsync(connection, transaction, dialect, options.WorldId, 1, token);
        await ExecuteAsync(connection, transaction,
            "INSERT INTO CharacterItem (CharacterItemId,CharacterId,Code,Quantity) VALUES (@item,@id,@code,@quantity)", token,
            ("@item", itemId), ("@id", characterId), ("@code", itemCode), ("@quantity", Math.Min(1, maxStack)));
        return true;
    }

    /// <summary>지금 레벨로 배울 수 있는 직업 스킬 중 아직 배우지 않은 것을 습득한다. 새로 배운 스킬 번호를 돌려준다.</summary>
    private async Task<List<int>> LearnSkillsAsync(DbConnection connection, DbTransaction transaction, long characterId,
        IEnumerable<SkillData> skills, int level, int classCode, long now, CancellationToken token)
    {
        var learned = new List<int>();
        foreach (var skill in skills.Where(skill => skill.RequiredLevel <= level
            && (skill.ClassCode == classCode || skill.ClassCode == 255)))
        {
            var inserted = await ExecuteAsync(connection, transaction,
                "INSERT INTO CharacterSkill (CharacterId,SkillId,SkillLevel,LearnedAtUnixMs)"
                + " SELECT @id,@skill,1,@now"
                + " WHERE NOT EXISTS (SELECT 1 FROM CharacterSkill WHERE CharacterId=@id AND SkillId=@skill)", token,
                ("@id", characterId), ("@skill", skill.SkillId), ("@now", now));
            if (inserted == 1)
            {
                learned.Add(skill.SkillId);
            }
        }

        return learned;
    }

    private sealed record QuestCharacter(int Level, long Exp, long Gold, int ClassCode);
}
