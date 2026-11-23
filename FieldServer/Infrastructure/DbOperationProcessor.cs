using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Threading.Channels;
using Microsoft.Extensions.Logging;
using SharedProtocol;

namespace FieldServer.Infrastructure;

// Field 루프와 DBWorker HTTP 왕복을 분리한다. 완료 결과만 호출자에게 돌려준다.
// 레인마다 소비자를 여럿 두되, 요청은 캐릭터 ID로 소비자를 고른다. 같은 캐릭터의 요청(입장 → 반납, 보상 → 상점)은
// 언제나 같은 줄에 서므로 들어온 순서가 지켜지고, 다른 캐릭터끼리는 서로를 기다리지 않는다.
public sealed class DbOperationProcessor(DbWorkerClient client, FieldOptions options, ILogger<DbOperationProcessor> logger, FieldMetrics? metrics = null) : BackgroundService
{
    private readonly DbWorkerClient _client = client;
    private readonly FieldOptions _options = options;
    private readonly FieldMetrics _metrics = metrics ?? new FieldMetrics();
    // 칸 수는 소비자 하나당이다. 소비자를 늘리면 레인 전체의 칸도 함께 늘어난다.
    private readonly Lane _admission = new(options.AdmissionWorkers, AdmissionCapacityPerWorker);
    private readonly Lane _save = new(options.SaveWorkers, 128);
    private readonly Lane _content = new(options.ContentWorkers, 128);

    /// <summary>입장 레인 소비자 하나가 붙잡아 두는 대기 칸 수. 정상 종료가 동시에 띄우는 퇴장 수는 이보다 작아야 한다.</summary>
    public const int AdmissionCapacityPerWorker = 64;

    /// <summary>
    /// 치팅 관찰 기록을 올린다. <b>이 큐를 지나지 않는다</b> —
    /// 이 큐는 캐릭터 상태를 바꾸는 요청들이 순서를 지키려고 줄을 서는 곳이고, 관찰 기록은 그 순서와
    /// 아무 상관이 없다. 여기에 끼워 넣으면 저장·보상 같은 것들이 관찰 기록 뒤에서 기다리게 된다.
    /// </summary>
    public Task<bool> ReportAnomalyAsync(AnomalyReportRequest request, CancellationToken token)
        => _client.ReportAnomalyAsync(request, token);

    public Task<CharacterServiceResponse<RuntimeData>> AcquireAsync(FieldJoinRequest request, string owner, CancellationToken token)
        => EnqueueAsync(DbLane.Admission, request.CharacterId, stop => _client.AcquireAsync(request, owner, stop), Overloaded<RuntimeData>(), token);

    public Task<CharacterServiceResponse<RuntimeData>> SaveAsync(PlayerSave state, DbLane lane, CancellationToken token)
        => EnqueueAsync(lane, state.CharacterId, stop => _client.SaveAsync(state, stop), Overloaded<RuntimeData>(), token);

    public Task<CharacterServiceResponse<object>> ReleaseAsync(PlayerSave state, CancellationToken token)
        => EnqueueAsync(DbLane.Admission, state.CharacterId, stop => _client.ReleaseAsync(state, stop), Overloaded<object>(), token);

    public Task<CharacterServiceResponse<EquipmentStateData>> LoadEquipmentAsync(int worldId, long characterId, CancellationToken token)
        => EnqueueAsync(DbLane.Content, characterId, stop => _client.LoadEquipmentAsync(worldId, characterId, stop), Overloaded<EquipmentStateData>(), token);

    public Task<CharacterServiceResponse<EquipmentStateData>> ChangeEquipmentAsync(EquipmentSaveRequest request, CancellationToken token)
        => EnqueueAsync(DbLane.Content, request.CharacterId, stop => _client.ChangeEquipmentAsync(request, stop), Overloaded<EquipmentStateData>(), token);

    public Task<CharacterServiceResponse<SkillCatalogData>> SkillsAsync(int worldId, CancellationToken token)
        => EnqueueAsync(DbLane.Content, NoCharacter, stop => _client.SkillsAsync(worldId, stop), Overloaded<SkillCatalogData>(), token);

    public Task<CharacterServiceResponse<CombatCatalogData>> CombatCatalogAsync(int worldId, CancellationToken token)
        => EnqueueAsync(DbLane.Content, NoCharacter, stop => _client.CombatCatalogAsync(worldId, stop), Overloaded<CombatCatalogData>(), token);

    public Task<CharacterServiceResponse<NpcSpawnCatalogData>> NpcSpawnsAsync(int worldId, IEnumerable<int> mapIds, CancellationToken token)
        => EnqueueAsync(DbLane.Content, NoCharacter, stop => _client.NpcSpawnsAsync(worldId, mapIds, stop), Overloaded<NpcSpawnCatalogData>(), token);

    public Task<CharacterServiceResponse<CombatRewardData>> RewardAsync(CombatRewardRequest request, CancellationToken token)
        => EnqueueAsync(DbLane.Content, request.CharacterId, stop => _client.RewardAsync(request, stop), Overloaded<CombatRewardData>(), token);

    public Task<CharacterServiceResponse<object>> DiscardItemAsync(ItemDiscardRequest request, CancellationToken token)
        => EnqueueAsync(DbLane.Content, request.CharacterId, stop => _client.DiscardItemAsync(request, stop), Overloaded<object>(), token);

    // ---- 6단계 콘텐츠 --------------------------------------------------------------

    public Task<CharacterServiceResponse<ShopResultData>> ShopAsync(ShopCommandRequestData request, CancellationToken token)
        => EnqueueAsync(DbLane.Content, request.CharacterId, stop => _client.ShopAsync(request, stop), Overloaded<ShopResultData>(DbWorkerClient.EconomyUnavailable), token);

    public Task<CharacterServiceResponse<MailListData>> MailListAsync(MailListRequestData request, CancellationToken token)
        => EnqueueAsync(DbLane.Content, request.CharacterId, stop => _client.MailListAsync(request, stop), Overloaded<MailListData>(DbWorkerClient.EconomyUnavailable), token);

    public Task<CharacterServiceResponse<ShopResultData>> MailClaimAsync(MailClaimRequestData request, CancellationToken token)
        => EnqueueAsync(DbLane.Content, request.CharacterId, stop => _client.MailClaimAsync(request, stop), Overloaded<ShopResultData>(DbWorkerClient.EconomyUnavailable), token);

    public Task<CharacterServiceResponse<object>> TradeSettleAsync(TradeSettleRequestData request, CancellationToken token)
        => EnqueueAsync(DbLane.Content, request.LeftCharacterId, stop => _client.TradeSettleAsync(request, stop), Overloaded<object>(DbWorkerClient.EconomyUnavailable), token);

    public Task<CharacterServiceResponse<QuestListData>> QuestListAsync(QuestListRequestData request, CancellationToken token)
        => EnqueueAsync(DbLane.Content, request.CharacterId, stop => _client.QuestListAsync(request, stop), Overloaded<QuestListData>(), token);

    public Task<CharacterServiceResponse<QuestCommandResultData>> QuestAcceptAsync(QuestCommandRequestData request, CancellationToken token)
        => EnqueueAsync(DbLane.Content, request.CharacterId, stop => _client.QuestAcceptAsync(request, stop), Overloaded<QuestCommandResultData>(), token);

    public Task<CharacterServiceResponse<QuestCommandResultData>> QuestCompleteAsync(QuestCommandRequestData request, CancellationToken token)
        => EnqueueAsync(DbLane.Content, request.CharacterId, stop => _client.QuestCompleteAsync(request, stop), Overloaded<QuestCommandResultData>(), token);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _metrics.SetDbQueueDepthProvider(DbQueueDepths);
        var readers = _admission.Readers.Concat(_save.Readers).Concat(_content.Readers);
        await Task.WhenAll(readers.Select(reader => ConsumeAsync(reader, stoppingToken)));
    }

    // 각 작업의 예외는 EnqueueAsync가 TaskCompletionSource로 호출자에게 돌린다. 소비자 하나가 죽어 레인 전체가 멈추지 않는다.
    private async Task ConsumeAsync(ChannelReader<Func<CancellationToken, Task>> reader, CancellationToken token)
    {
        await foreach (var operation in reader.ReadAllAsync(token))
        {
            try { await operation(token); }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
            catch (Exception exception) { logger.LogError(exception, "Field DB operation consumer failed."); }
        }
    }

    private async Task<T> EnqueueAsync<T>(DbLane lane, long characterId, Func<CancellationToken, Task<T>> operation, T overloaded, CancellationToken token)
    {
        // 큐를 건너면 호출자의 실행 흐름이 끊긴다. 추적 문맥을 여기서 캡처해 배경 루프에서 되살린다.
        // 이것이 없으면 DBWorker 호출이 새 트레이스로 시작해 입장 요청이 Gateway부터 이어지지 않고, 로그의 상관 ID도 끊긴다.
        var caller = Activity.Current;
        var completion = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!LaneOf(lane).TryWrite(characterId, async stop =>
        {
            var previous = Activity.Current;
            Activity.Current = caller;
            try { completion.TrySetResult(await operation(stop)); }
            catch (Exception exception) { completion.TrySetException(exception); }
            finally { Activity.Current = previous; }
        }))
        {
            _metrics.DbQueueRejected(lane);
            return overloaded;
        }
        return await completion.Task.WaitAsync(token);
    }

    private static CharacterServiceResponse<T> Overloaded<T>(int result = (int)CharacterServiceResult.Overloaded)
        => new() { Result = result };

    private IEnumerable<Measurement<int>> DbQueueDepths()
    {
        yield return new Measurement<int>(_admission.Count, new TagList { { "lane", DbLane.Admission.ToString() } });
        yield return new Measurement<int>(_save.Count, new TagList { { "lane", DbLane.Save.ToString() } });
        yield return new Measurement<int>(_content.Count, new TagList { { "lane", DbLane.Content.ToString() } });
    }

    private Lane LaneOf(DbLane lane) => lane switch
    {
        DbLane.Admission => _admission,
        DbLane.Save => _save,
        _ => _content,
    };

    /// <summary>캐릭터와 상관없는 요청(기획 표 읽기)이 서는 자리. 첫 번째 소비자로 간다.</summary>
    private const long NoCharacter = 0;

    /// <summary>한 레인. 소비자 하나에 유한 큐 하나를 붙이고, 캐릭터 ID로 큐를 고른다.</summary>
    private sealed class Lane
    {
        private readonly Channel<Func<CancellationToken, Task>>[] _queues;

        public Lane(int workers, int capacityPerWorker)
            => _queues = Enumerable.Range(0, workers)
                .Select(_ => Channel.CreateBounded<Func<CancellationToken, Task>>(new BoundedChannelOptions(capacityPerWorker) { FullMode = BoundedChannelFullMode.Wait }))
                .ToArray();

        public IEnumerable<ChannelReader<Func<CancellationToken, Task>>> Readers => _queues.Select(queue => queue.Reader);

        public int Count => _queues.Sum(queue => queue.Reader.Count);

        public bool TryWrite(long characterId, Func<CancellationToken, Task> operation)
            => _queues[(int)((ulong)characterId % (ulong)_queues.Length)].Writer.TryWrite(operation);
    }
}
