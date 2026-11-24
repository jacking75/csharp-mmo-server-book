using System.Data.Common;
using SharedPersistence;
using SharedProtocol;
using SharedWorld;

namespace DBWorkerServer;

// NPC 처치 보상: 경험치·레벨·골드·드롭 아이템·파티 경험치·퀘스트 진행도·스킬 습득을 한 트랜잭션으로 반영한다.
public sealed partial class CombatRepository
{
    public Task<CharacterServiceResponse<CombatRewardData>> RewardAsync(CombatRewardRequest request, CancellationToken token)
        => RetryDatabaseFailureAsync(() => RewardAttemptAsync(request, token), token);

    private async Task<CharacterServiceResponse<CombatRewardData>> RewardAttemptAsync(CombatRewardRequest request, CancellationToken token)
    {
        if (!ValidRewardRequest(request))
        {
            return Fail<CombatRewardData>(CharacterServiceResult.InvalidRequest, request.RequestId);
        }

        try
        {
            using var writeLease = await DatabaseWriteGate.EnterAsync(dialect.Provider, token);
            // 레벨 곡선·아이템 정의·스킬 정의는 Master DB의 정적 자료다. Game 트랜잭션 밖에서 먼저 읽는다.
            var levels = await LevelCurveAsync(token);
            var stacks = await StackLimitsAsync(token);
            var skills = await ClassSkillsAsync(request.ClassCode, token);
            // 퀘스트 정의도 Master DB의 정적 자료다. 진행도 갱신은 아래 Game 트랜잭션 안에서 함께 한다.
            var questDefinitions = request.NpcTypeId > 0 ? await quests.DefinitionsAsync(token) : [];

            await using var connection = await connections.OpenAsync("Game", token);
            await using var transaction = await dialect.BeginWriteTransactionAsync(connection, token);

            var payloadHash = Hash(request);
            var existing = await ReceiptAsync<CombatRewardData>(
                connection, transaction, request.RequestId, "combat-reward", payloadHash, token);
            if (existing is not null)
            {
                return existing;
            }

            if (!await ReserveReceiptAsync(connection, transaction, request.RequestId, "combat-reward", payloadHash, token))
            {
                await transaction.RollbackAsync(token);
                return Fail<CombatRewardData>(CharacterServiceResult.DatabaseFailure, request.RequestId);
            }

            var now = await dialect.GetDatabaseUnixMillisecondsAsync(connection, transaction, token);
            var progress = await ProgressAsync(connection, transaction, request, now, token);
            if (progress is null)
            {
                await transaction.RollbackAsync(token);
                return Fail<CombatRewardData>(CharacterServiceResult.OwnershipMismatch, request.RequestId);
            }

            var (level, exp, gold) = progress.Value;
            // 파티가 있으면 경험치를 인원수로 나눈다. 나머지는 처치자가 갖는다.
            // 골드와 아이템은 나누지 않는다 — 아이템을 나누면 그 자리가 곧 복사 버그의 통로가 된다.
            var share = request.PartyMemberIds.Count == 0 ? request.Exp : request.Exp / (request.PartyMemberIds.Count + 1);
            var ownExp = request.Exp - share * request.PartyMemberIds.Count;
            exp += ownExp;
            if (!GoldMath.TryAdd(gold, request.Gold, out gold))
            {
                await transaction.RollbackAsync(token);
                return Fail<CombatRewardData>(CharacterServiceResult.InvalidRequest, request.RequestId);
            }

            var startLevel = level;
            (level, exp) = Progression.LevelUp(NeedExp(levels), level, exp);
            await ExecuteAsync(connection, transaction,
                "UPDATE Character SET Exp=@exp,Level=@level,Gold=@gold WHERE CharacterId=@id", token,
                ("@exp", exp), ("@level", level), ("@gold", gold), ("@id", request.CharacterId));

            // Field가 가방에 넣은 결과가 DB에서도 성립하지 않으면 보상 전체를 거절한다. Field 메모리와 DB가 이미 어긋났다는 뜻이고,
            // 일부만 반영하면 어긋남이 굳는다. Field는 이 거절을 받고 메모리의 보상을 되돌린다.
            var granted = await GrantItemsAsync(connection, transaction, request, stacks, token);
            if (granted is null)
            {
                await transaction.RollbackAsync(token);
                return Fail<CombatRewardData>(CharacterServiceResult.VersionConflict, request.RequestId);
            }

            var partyRewards = await RewardPartyAsync(connection, transaction, request, share, levels, token);

            // 퀘스트 진행도를 같은 트랜잭션에서 올린다. 이미 열려 있는 트랜잭션이라 왕복이 늘지 않는다.
            if (request.NpcTypeId > 0)
            {
                await quests.AdvanceKillProgressAsync(
                    connection, transaction, request.CharacterId, request.NpcTypeId, questDefinitions, token);
            }

            var learned = await LearnUnlockedSkillsAsync(
                connection, transaction, request.CharacterId, skills, startLevel, level, now, token);

            var response = Ok(new CombatRewardData
            {
                Level = level,
                Exp = exp,
                NeedExp = levels.TryGetValue(level, out var nextNeed) ? nextNeed : 0,
                Gold = gold,
                LeveledUp = level > startLevel,
                GrantedItemCodes = granted,
                LearnedSkillIds = learned,
                PartyRewards = partyRewards,
            }, request.RequestId);
            await CompleteReceiptAsync(connection, transaction, request.RequestId, response, token);
            await transaction.CommitAsync(token);

            // 로그와 랭킹은 커밋이 끝난 뒤에만 건드린다. 롤백된 트랜잭션의 보상이 남으면 정산과 순위가 어긋난다.
            LogReward(request, response.Data!, startLevel, now);
            ranking?.Record(request.CharacterId, level, killDelta: 1);
            foreach (var member in partyRewards)
            {
                ranking?.Record(member.CharacterId, member.Level, killDelta: 0);
            }

            return response;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            return FailFromDatabase<CombatRewardData>(exception, nameof(RewardAsync), request.RequestId);
        }
    }

    private static bool ValidRewardRequest(CombatRewardRequest request)
        => ValidRequestId(request.RequestId) && request.CharacterId > 0 && ValidOwner(request.OwnerId) && request.OwnerEpoch > 0
            && request.Exp >= 0 && request.Gold >= 0 && request.Items.Count <= CombatRewardRequest.MaxItemCodes
            && request.Items.All(item => item.ItemCode > 0 && (item.StackOnItemId > 0) != (item.NewItemId > 0))
            && request.Items.Where(item => item.NewItemId > 0).Select(item => item.NewItemId).Distinct().Count()
                == request.Items.Count(item => item.NewItemId > 0)
            && request.PartyMemberIds.Count <= 8 && !request.PartyMemberIds.Contains(request.CharacterId)
            && request.PartyMemberIds.Distinct().Count() == request.PartyMemberIds.Count;

    private static Func<int, long> NeedExp(Dictionary<int, long> levels) => level => levels.TryGetValue(level, out var need) ? need : 0;

    /// <summary>파티원 몫도 같은 트랜잭션 안에서 반영한다. 따로 커밋하면 중간 실패가 곧 경험치 유실이다.</summary>
    private async Task<List<PartyRewardData>> RewardPartyAsync(DbConnection connection, DbTransaction transaction,
        CombatRewardRequest request, long share, Dictionary<int, long> levels, CancellationToken token)
    {
        var partyRewards = new List<PartyRewardData>();
        foreach (var memberId in request.PartyMemberIds)
        {
            if (share <= 0)
            {
                break;
            }

            var member = await MemberProgressAsync(connection, transaction, memberId, token);
            if (member is null)
            {
                continue;
            }

            var (memberLevel, memberExp) = member.Value;
            var memberStartLevel = memberLevel;
            memberExp += share;
            (memberLevel, memberExp) = Progression.LevelUp(NeedExp(levels), memberLevel, memberExp);
            await ExecuteAsync(connection, transaction, "UPDATE Character SET Exp=@exp,Level=@level WHERE CharacterId=@id", token,
                ("@exp", memberExp), ("@level", memberLevel), ("@id", memberId));

            partyRewards.Add(new PartyRewardData
            {
                CharacterId = memberId,
                Level = memberLevel,
                Exp = memberExp,
                NeedExp = levels.TryGetValue(memberLevel, out var memberNeed) ? memberNeed : 0,
                LeveledUp = memberLevel > memberStartLevel,
            });
        }

        return partyRewards;
    }

    /// <summary>
    /// Field가 가방에 넣은 그대로 드롭 아이템을 쓴다. 쌓은 칸은 DB에서도 같은 아이템이고 자리가 남아 있어야 하며,
    /// 새 칸은 이 월드가 내준 번호이고 가방 자리가 남아 있어야 한다. 하나라도 성립하지 않으면 null이다.
    /// </summary>
    private async Task<List<int>?> GrantItemsAsync(DbConnection connection, DbTransaction transaction,
        CombatRewardRequest request, Dictionary<int, int> stacks, CancellationToken token)
    {
        var newIds = request.Items.Where(item => item.NewItemId > 0).Select(item => item.NewItemId).ToList();
        if (!await ItemIdSequence.IssuedAsync(connection, transaction, dialect, options.WorldId, newIds, token)
            || await InventoryCountAsync(connection, transaction, request.CharacterId, token) + newIds.Count > options.InventoryCapacity)
        {
            return null;
        }

        foreach (var item in request.Items)
        {
            if (!stacks.TryGetValue(item.ItemCode, out var maxStack))
            {
                return null;
            }

            if (item.StackOnItemId > 0)
            {
                if (await ExecuteAsync(connection, transaction,
                        "UPDATE CharacterItem SET Quantity=Quantity+1 WHERE CharacterItemId=@item AND CharacterId=@id AND Code=@code"
                        + " AND Status=0 AND Quantity<@max", token,
                        ("@item", item.StackOnItemId), ("@id", request.CharacterId), ("@code", item.ItemCode), ("@max", maxStack)) != 1)
                {
                    return null;
                }

                continue;
            }

            await ExecuteAsync(connection, transaction,
                "INSERT INTO CharacterItem (CharacterItemId,CharacterId,Code,Quantity) VALUES (@item,@id,@code,1)", token,
                ("@item", item.NewItemId), ("@id", request.CharacterId), ("@code", item.ItemCode));
        }

        return [.. request.Items.Select(item => item.ItemCode)];
    }

    /// <summary>레벨업으로 새로 조건을 만족한 스킬은 그 자리에서 습득한다. 이미 배운 스킬은 PRIMARY KEY가 막는다.</summary>
    private async Task<List<int>> LearnUnlockedSkillsAsync(DbConnection connection, DbTransaction transaction, long characterId,
        List<(int SkillId, int RequiredLevel)> skills, int startLevel, int level, long now, CancellationToken token)
    {
        var learned = Progression.UnlockedSkills(skills, startLevel, level);
        foreach (var skillId in learned)
        {
            await ExecuteAsync(connection, transaction,
                "INSERT INTO CharacterSkill (CharacterId,SkillId,SkillLevel,LearnedAtUnixMs) SELECT @id,@skill,1,@now"
                + " WHERE NOT EXISTS (SELECT 1 FROM CharacterSkill WHERE CharacterId=@id AND SkillId=@skill)", token,
                ("@id", characterId), ("@skill", skillId), ("@now", now));
        }

        return learned;
    }

    /// <summary>파티원의 현재 레벨·경험치. 지워진 캐릭터면 null이다. lease는 보지 않는다 — 이 캐릭터의 주인은 다른 Field일 수 있다.</summary>
    private async Task<(int Level, long Exp)?> MemberProgressAsync(DbConnection connection, DbTransaction transaction, long characterId,
        CancellationToken token)
    {
        await using var command = Command(connection, transaction, "SELECT Level,Exp FROM Character WHERE CharacterId=@id AND IsDelete=0"
            + (dialect.Provider == DatabaseProvider.Sqlite ? string.Empty : " FOR UPDATE"));
        Add(command, "@id", characterId);

        await using var reader = await command.ExecuteReaderAsync(token);
        if (!await reader.ReadAsync(token))
        {
            return null;
        }

        return (Convert.ToInt32(reader.GetValue(0)), Convert.ToInt64(reader.GetValue(1)));
    }

    /// <summary>
    /// 커밋된 보상을 BI 로그로 남긴다. 여기서 남기는 것은 DBWorker만 확실히 아는 사실 —
    /// 실제로 오른 레벨, 실제로 들어간 아이템, 변동 뒤 잔액 — 뿐이다.
    /// NPC 종류·스킬처럼 Field만 아는 것은 Field가 따로 보낸다.
    /// </summary>
    private void LogReward(CombatRewardRequest request, CombatRewardData data, int startLevel, long now)
    {
        if (gameLog is null)
        {
            return;
        }

        var records = new List<GameEventRecord>();
        for (var level = startLevel + 1; level <= data.Level; level++)
        {
            records.Add(Event(GameEventType.LevelUp, now, request.CharacterId, level));
        }

        foreach (var member in data.PartyRewards.Where(member => member.LeveledUp))
        {
            records.Add(Event(GameEventType.LevelUp, now, member.CharacterId, member.Level, 0, 0, "party"));
        }

        foreach (var code in data.GrantedItemCodes)
        {
            records.Add(Event(GameEventType.ItemGain, now, request.CharacterId, code, 1, 0, "npc_drop"));
        }

        if (request.Gold > 0)
        {
            records.Add(Event(GameEventType.CurrencyChange, now, request.CharacterId, request.Gold, data.Gold, 0, "npc_kill"));
        }

        if (records.Count > 0)
        {
            gameLog.Enqueue(records);
        }
    }

    private GameEventRecord Event(string type, long now, long characterId, long a, long b = 0, long c = 0, string detail = "")
        => new()
        {
            EventType = type,
            OccurredAtUnixMs = now,
            WorldId = options.WorldId,
            CharacterId = characterId,
            IntA = a,
            IntB = b,
            IntC = c,
            Detail = detail,
        };

    /// <summary>lease를 쥔 소유자에게만 현재 레벨·경험치·골드를 돌려준다. 아니면 null이다.</summary>
    private async Task<(int Level, long Exp, long Gold)?> ProgressAsync(DbConnection connection, DbTransaction transaction,
        CombatRewardRequest request, long now, CancellationToken token)
    {
        await using var command = Command(connection, transaction,
            "SELECT Character.Level,Character.Exp,Character.Gold"
            + " FROM Character JOIN CharacterRuntime ON Character.CharacterId=CharacterRuntime.CharacterId"
            + " WHERE Character.CharacterId=@id AND Character.IsDelete=0 AND CharacterRuntime.OwnerId=@owner"
            + " AND CharacterRuntime.OwnerEpoch=@epoch AND CharacterRuntime.LeaseExpiresAtUnixMs>=@now"
            // 잠금 읽기다. 읽은 경험치·골드에 더해 절대값으로 쓰므로, 격리 수준에 기대지 않고 읽은 뒤 쓰기 전까지 아무도 바꾸지 못하게 한다.
            + (dialect.Provider == DatabaseProvider.Sqlite ? string.Empty : " FOR UPDATE"));
        Add(command, "@id", request.CharacterId);
        Add(command, "@owner", request.OwnerId);
        Add(command, "@epoch", request.OwnerEpoch);
        Add(command, "@now", now);

        await using var reader = await command.ExecuteReaderAsync(token);
        if (!await reader.ReadAsync(token))
        {
            return null;
        }

        return (Convert.ToInt32(reader.GetValue(0)), Convert.ToInt64(reader.GetValue(1)), Convert.ToInt64(reader.GetValue(2)));
    }

    private async Task<int> InventoryCountAsync(DbConnection connection, DbTransaction transaction, long characterId,
        CancellationToken token)
        => Convert.ToInt32(await ScalarAsync(connection, transaction,
            "SELECT COUNT(*) FROM CharacterItem WHERE CharacterId=@id AND Status=0", token, ("@id", characterId)));

    private async Task<Dictionary<int, long>> LevelCurveAsync(CancellationToken token)
    {
        await using var connection = await connections.OpenReadAsync("Master", token);
        var levels = new Dictionary<int, long>();
        await ReadAsync(connection, null, "SELECT Level,NeedExp FROM LevelExp", token,
            reader => levels[Convert.ToInt32(reader.GetValue(0))] = Convert.ToInt64(reader.GetValue(1)));
        return levels;
    }

    private async Task<Dictionary<int, int>> StackLimitsAsync(CancellationToken token)
    {
        await using var connection = await connections.OpenReadAsync("Master", token);
        var stacks = new Dictionary<int, int>();
        await ReadAsync(connection, null, "SELECT Code,MaxStack FROM Item", token,
            reader => stacks[Convert.ToInt32(reader.GetValue(0))] = Convert.ToInt32(reader.GetValue(1)));
        return stacks;
    }

    private async Task<List<(int SkillId, int RequiredLevel)>> ClassSkillsAsync(byte classCode, CancellationToken token)
    {
        await using var connection = await connections.OpenReadAsync("Master", token);
        var skills = new List<(int, int)>();
        await ReadAsync(connection, null,
            "SELECT SkillId,RequiredLevel FROM Skill WHERE Enabled=1 AND (ClassCode=@class OR ClassCode=255) ORDER BY SkillId", token,
            reader => skills.Add((Convert.ToInt32(reader.GetValue(0)), Convert.ToInt32(reader.GetValue(1)))), ("@class", (int)classCode));
        return skills;
    }
}
