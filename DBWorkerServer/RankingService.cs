using System.Data.Common;

using SharedPersistence;
using SharedProtocol;
using StackExchange.Redis;

namespace DBWorkerServer;

/// <summary>
/// 랭킹(C06). Redis Sorted Set 이 주인이다.
///
/// DB로 하면 순위 질의가 매번 전체 정렬이 되고, 그 질의가 게임 트랜잭션과 같은 자원을 다툰다.
/// Sorted Set 은 갱신도 조회도 로그 시간이고, 잃어도 다음 갱신에서 되살아나는 파생 자료다.
///
/// <b>실시간과 스냅샷을 함께 둔다.</b> 실시간 순위는 초 단위로 흔들려서 "지금 12위"가 화면을 새로 그릴 때마다
/// 달라진다. 그래서 주기마다 사본을 떠 두고, 목록 화면은 그 사본을 본다("몇 시 기준"을 함께 보여 준다).
/// 자기 순위만 실시간으로 보고 싶을 때는 실시간 쪽을 읽는다.
///
/// 동점 처리: Sorted Set 은 점수가 같으면 사전순이 된다. 여기서는 캐릭터 번호가 멤버이므로
/// 같은 점수면 번호가 작은 쪽(먼저 만든 캐릭터)이 앞선다 — 임의로 뒤집히지 않는 규칙이면 충분하다.
/// </summary>
public sealed class RankingService(IConnectionMultiplexer redis, IRelationalConnectionFactory connections,
    IDatabaseDialect dialect, DbWorkerOptions options, ILogger<RankingService> logger)
{
    /// <summary>한 번에 돌려주는 최대 인원. 페이징은 Offset 으로 한다.</summary>
    public const int MaxPageSize = 50;

    /// <summary>보관하는 최대 순위. 그 아래는 잘라 낸다 — 전체를 들고 있어 봐야 아무도 보지 않는다.</summary>
    private const int BoardCapacity = 1000;

    /// <summary>레벨과 처치 수를 갱신한다. 실패해도 게임은 계속 돈다 — 랭킹은 파생 자료다.</summary>
    public void Record(long characterId, int level, int killDelta)
    {
        try
        {
            var database = redis.GetDatabase();
            database.SortedSetAdd(RankingKeys.Board(options.WorldId, RankingBoard.Level), characterId, level, CommandFlags.FireAndForget);
            if (killDelta > 0)
                database.SortedSetIncrement(RankingKeys.Board(options.WorldId, RankingBoard.Kills), characterId, killDelta, CommandFlags.FireAndForget);
        }
        catch (RedisException exception)
        {
            logger.LogWarning(exception, "Ranking update failed. Character={CharacterId}", characterId);
        }
    }

    public async Task<CharacterServiceResponse<RankingListData>> QueryAsync(RankingQueryRequest request, CancellationToken token)
    {
        if (!Enum.IsDefined((RankingBoard)request.Board) || request.Offset < 0 || request.Count is < 1 or > MaxPageSize)
            return new CharacterServiceResponse<RankingListData> { Result = (int)CharacterServiceResult.InvalidRequest };

        var board = (RankingBoard)request.Board;
        var key = request.Snapshot ? RankingKeys.Snapshot(options.WorldId, board) : RankingKeys.Board(options.WorldId, board);
        try
        {
            var database = redis.GetDatabase();
            var entries = await database.SortedSetRangeByRankWithScoresAsync(key, request.Offset, request.Offset + request.Count - 1, Order.Descending);
            var data = new RankingListData();
            for (var index = 0; index < entries.Length; index++)
            {
                data.Entries.Add(new RankingEntryData
                {
                    Rank = request.Offset + index + 1,
                    CharacterId = (long)entries[index].Element,
                    Score = (long)entries[index].Score,
                });
            }

            if (request.Snapshot)
            {
                var takenAt = await database.StringGetAsync(RankingKeys.SnapshotTime(options.WorldId, board));
                data.SnapshotAtUnixMs = takenAt.HasValue ? (long)takenAt : 0;
            }

            if (request.CharacterId > 0)
            {
                var rank = await database.SortedSetRankAsync(key, request.CharacterId, Order.Descending);
                data.MyRank = rank.HasValue ? (int)rank.Value + 1 : 0;
            }

            await FillNamesAsync(data, token);
            return new CharacterServiceResponse<RankingListData> { Result = 0, Data = data };
        }
        catch (RedisException exception)
        {
            logger.LogWarning(exception, "Ranking query failed. Board={Board}", board);
            return new CharacterServiceResponse<RankingListData> { Result = (int)CharacterServiceResult.Overloaded };
        }
    }

    /// <summary>
    /// 실시간 순위를 사본으로 뜬다(C06). 스냅샷 서비스가 주기마다 부른다.
    /// 사본을 새 키에 만든 뒤 이름을 바꿔 끼운다 — 지우고 다시 채우면 그 사이에 빈 목록이 보인다.
    /// </summary>
    public async Task TakeSnapshotAsync(CancellationToken token)
    {
        foreach (var board in Enum.GetValues<RankingBoard>())
        {
            try
            {
                var database = redis.GetDatabase();
                var source = RankingKeys.Board(options.WorldId, board);
                var staging = RankingKeys.Snapshot(options.WorldId, board) + ":staging";
                var entries = await database.SortedSetRangeByRankWithScoresAsync(source, 0, BoardCapacity - 1, Order.Descending);
                if (entries.Length == 0) continue;

                await database.KeyDeleteAsync(staging);
                await database.SortedSetAddAsync(staging, entries);
                await database.KeyRenameAsync(staging, RankingKeys.Snapshot(options.WorldId, board));
                await database.StringSetAsync(RankingKeys.SnapshotTime(options.WorldId, board), DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());

                // 실시간 판은 상한을 넘긴 꼬리를 잘라 낸다. 아무도 보지 않는 순위를 계속 들고 있을 이유가 없다.
                await database.SortedSetRemoveRangeByRankAsync(source, 0, -(BoardCapacity + 1));
            }
            catch (RedisException exception)
            {
                logger.LogWarning(exception, "Ranking snapshot failed. Board={Board}", board);
            }
        }
    }

    // 이름은 Redis에 두지 않는다. 닉네임이 바뀌면 두 곳을 함께 고쳐야 하고, 그 둘은 반드시 어긋난다.
    private async Task FillNamesAsync(RankingListData data, CancellationToken token)
    {
        if (data.Entries.Count == 0) return;
        var names = new Dictionary<long, string>();
        await using var connection = await connections.OpenAsync("Game", token);
        await using var command = connection.CreateCommand();
        var parameters = data.Entries.Select((entry, index) => (Name: $"@c{index}", entry.CharacterId)).ToArray();
        command.CommandText = SqlIdentifierQuoter.Quote(
            $"SELECT CharacterId,Nickname FROM Character WHERE CharacterId IN ({string.Join(",", parameters.Select(pair => pair.Name))})",
            dialect, ["CharacterId", "Character", "Nickname"]);
        foreach (var (name, characterId) in parameters)
        {
            var parameter = command.CreateParameter();
            parameter.ParameterName = name;
            parameter.Value = characterId;
            command.Parameters.Add(parameter);
        }

        await using (var reader = await command.ExecuteReaderAsync(token))
        {
            while (await reader.ReadAsync(token)) names[Convert.ToInt64(reader.GetValue(0))] = reader.GetString(1);
        }

        foreach (var entry in data.Entries) entry.Name = names.GetValueOrDefault(entry.CharacterId, string.Empty);
    }
}

/// <summary>랭킹 조회 요청(C06).</summary>
public sealed class RankingQueryRequest
{
    public int WorldId { get; set; }
    public byte Board { get; set; }
    public bool Snapshot { get; set; }
    public int Offset { get; set; }
    public int Count { get; set; } = 20;

    /// <summary>내 순위를 함께 알고 싶을 때 넣는다. 0이면 계산하지 않는다.</summary>
    public long CharacterId { get; set; }
}

/// <summary>
/// 주기마다 랭킹 사본을 뜬다(C06). 실시간 순위가 계속 흔들리는 것을 막는 것이 목적이다.
/// </summary>
public sealed class RankingSnapshotService(RankingService ranking, ILogger<RankingSnapshotService> logger) : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(5);

    protected override async Task ExecuteAsync(CancellationToken token)
    {
        using var timer = new PeriodicTimer(Interval);
        while (!token.IsCancellationRequested)
        {
            try { await timer.WaitForNextTickAsync(token); }
            catch (OperationCanceledException) { return; }
            try
            {
                await ranking.TakeSnapshotAsync(token);
                logger.LogDebug("Ranking snapshot taken.");
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
            catch (Exception exception) { logger.LogError(exception, "Ranking snapshot failed."); }
        }
    }
}
