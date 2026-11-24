using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using Microsoft.Extensions.Logging;
using SharedProtocol;

namespace FieldServer.Infrastructure;

/// <summary>
/// DB 스레드. 로직 스레드가 맡긴 DBWorker 요청을 전용 스레드에서 동기로 처리하고, 결과는 <see cref="LogicQueue"/>에 넣어 돌려준다.
/// 로직 스레드는 요청을 맡긴 뒤 기다리지 않고 다른 일을 하다가, 결과 일감을 꺼내면 맡겼던 처리를 그 자리에서 이어 간다.
///
/// 레인마다 스레드를 여럿 두되 요청은 캐릭터 ID로 스레드를 고른다. 같은 캐릭터의 요청(입장 → 반납, 보상 → 상점)은
/// 언제나 같은 스레드의 줄에 서므로 들어온 순서가 지켜지고, 다른 캐릭터끼리는 서로를 기다리지 않는다.
/// </summary>
public sealed class DbOperationProcessor(
    DbWorkerClient client, LogicQueue logic, FieldOptions options, ILogger<DbOperationProcessor> logger, FieldMetrics? metrics = null)
    : IHostedService, IDisposable
{
    private readonly DbWorkerClient _client = client;
    private readonly LogicQueue _logic = logic;
    private readonly ILogger<DbOperationProcessor> _logger = logger;
    private readonly FieldMetrics _metrics = metrics ?? new FieldMetrics();
    private readonly CancellationTokenSource _stopping = new();
    // 칸 수는 스레드 하나당이다. 스레드를 늘리면 레인 전체의 칸도 함께 늘어난다.
    private readonly Lane _admission = new(DbLane.Admission, options.AdmissionWorkers, AdmissionCapacityPerWorker);
    private readonly Lane _save = new(DbLane.Save, options.SaveWorkers, 128);
    private readonly Lane _content = new(DbLane.Content, options.ContentWorkers, 128);
    private readonly List<Thread> _threads = [];

    /// <summary>입장 레인 스레드 하나가 붙잡아 두는 대기 칸 수. 정상 종료가 동시에 띄우는 퇴장 수는 이보다 작아야 한다.</summary>
    public const int AdmissionCapacityPerWorker = 64;

    /// <summary>캐릭터와 상관없는 요청(기획 표 읽기)이 서는 자리. 첫 번째 스레드로 간다.</summary>
    private const long NoCharacter = 0;

    /// <summary>
    /// 치팅 관찰 기록을 올린다. <b>이 줄을 지나지 않는다</b> —
    /// 이 줄은 캐릭터 상태를 바꾸는 요청들이 순서를 지키려고 서는 곳이고, 관찰 기록은 그 순서와
    /// 아무 상관이 없다. 여기에 끼워 넣으면 저장·보상 같은 것들이 관찰 기록 뒤에서 기다리게 된다.
    /// </summary>
    public bool ReportAnomaly(AnomalyReportRequest request) => _client.ReportAnomaly(request);

    public void Acquire(FieldJoinRequest request, string owner, Action<CharacterServiceResponse<RuntimeData>> done)
        => Enqueue(
            DbLane.Admission, request.CharacterId, token => _client.Acquire(request, owner, token), Unavailable<RuntimeData>(), done);

    public void Save(PlayerSave state, DbLane lane, Action<CharacterServiceResponse<RuntimeData>> done)
        => Enqueue(lane, state.CharacterId, token => _client.Save(state, token), Unavailable<RuntimeData>(), done);

    public void Release(PlayerSave state, Action<CharacterServiceResponse<object>> done)
        => Enqueue(DbLane.Admission, state.CharacterId, token => _client.Release(state, token), Unavailable<object>(), done);

    public void LoadEquipment(int worldId, long characterId, Action<CharacterServiceResponse<EquipmentStateData>> done)
        => Enqueue(DbLane.Content, characterId, token => _client.LoadEquipment(worldId, characterId, token),
            Unavailable<EquipmentStateData>(), done);

    public void ChangeEquipment(EquipmentSaveRequest request, Action<CharacterServiceResponse<EquipmentStateData>> done)
        => Enqueue(DbLane.Content, request.CharacterId, token => _client.ChangeEquipment(request, token),
            Unavailable<EquipmentStateData>(), done);

    public void Skills(int worldId, Action<CharacterServiceResponse<SkillCatalogData>> done)
        => Enqueue(DbLane.Content, NoCharacter, token => _client.Skills(worldId, token), Unavailable<SkillCatalogData>(), done);

    public void CombatCatalog(int worldId, Action<CharacterServiceResponse<CombatCatalogData>> done)
        => Enqueue(DbLane.Content, NoCharacter, token => _client.CombatCatalog(worldId, token),
            Unavailable<CombatCatalogData>(), done);

    public void NpcSpawns(int worldId, IEnumerable<int> mapIds, Action<CharacterServiceResponse<NpcSpawnCatalogData>> done)
        => Enqueue(DbLane.Content, NoCharacter, token => _client.NpcSpawns(worldId, mapIds, token),
            Unavailable<NpcSpawnCatalogData>(), done);

    public void ItemCatalog(int worldId, Action<CharacterServiceResponse<ItemCatalogData>> done)
        => Enqueue(DbLane.Content, NoCharacter, token => _client.ItemCatalog(worldId, token), Unavailable<ItemCatalogData>(), done);

    public void ReserveItemIds(int worldId, int count, Action<CharacterServiceResponse<ItemIdBlockData>> done)
        => Enqueue(DbLane.Content, NoCharacter, token => _client.ReserveItemIds(worldId, count, token),
            Unavailable<ItemIdBlockData>(), done);

    public void Reward(CombatRewardRequest request, Action<CharacterServiceResponse<CombatRewardData>> done)
        => Enqueue(DbLane.Content, request.CharacterId, token => _client.Reward(request, token), Unavailable<CombatRewardData>(), done);

    public void DiscardItem(ItemDiscardRequest request, Action<CharacterServiceResponse<object>> done)
        => Enqueue(DbLane.Content, request.CharacterId, token => _client.DiscardItem(request, token), Unavailable<object>(), done);

    // ---- 6단계 콘텐츠 --------------------------------------------------------------

    public void Shop(ShopCommandRequestData request, Action<CharacterServiceResponse<ShopResultData>> done)
        => Enqueue(DbLane.Content, request.CharacterId, token => _client.Shop(request, token),
            Unavailable<ShopResultData>(DbWorkerClient.EconomyUnavailable), done);

    public void MailList(MailListRequestData request, Action<CharacterServiceResponse<MailListData>> done)
        => Enqueue(DbLane.Content, request.CharacterId, token => _client.MailList(request, token),
            Unavailable<MailListData>(DbWorkerClient.EconomyUnavailable), done);

    public void MailClaim(MailClaimRequestData request, Action<CharacterServiceResponse<ShopResultData>> done)
        => Enqueue(DbLane.Content, request.CharacterId, token => _client.MailClaim(request, token),
            Unavailable<ShopResultData>(DbWorkerClient.EconomyUnavailable), done);

    public void TradeSettle(TradeSettleRequestData request, Action<CharacterServiceResponse<object>> done)
        => Enqueue(DbLane.Content, request.LeftCharacterId, token => _client.TradeSettle(request, token),
            Unavailable<object>(DbWorkerClient.EconomyUnavailable), done);

    public void QuestList(QuestListRequestData request, Action<CharacterServiceResponse<QuestListData>> done)
        => Enqueue(DbLane.Content, request.CharacterId, token => _client.QuestList(request, token), Unavailable<QuestListData>(), done);

    public void QuestAccept(QuestCommandRequestData request, Action<CharacterServiceResponse<QuestCommandResultData>> done)
        => Enqueue(DbLane.Content, request.CharacterId, token => _client.QuestAccept(request, token),
            Unavailable<QuestCommandResultData>(DbWorkerClient.QuestUnavailable), done);

    public void QuestComplete(QuestCommandRequestData request, Action<CharacterServiceResponse<QuestCommandResultData>> done)
        => Enqueue(DbLane.Content, request.CharacterId, token => _client.QuestComplete(request, token),
            Unavailable<QuestCommandResultData>(DbWorkerClient.QuestUnavailable), done);

    public Task StartAsync(CancellationToken cancellationToken)
    {
        _metrics.SetDbQueueDepthProvider(DbQueueDepths);

        foreach (var lane in new[] { _admission, _save, _content })
        {
            for (var index = 0; index < lane.Queues.Length; index++)
            {
                var queue = lane.Queues[index];
                var thread = new Thread(() => Consume(queue)) { IsBackground = true, Name = $"field-db-{lane.Name}-{index}" };
                _threads.Add(thread);
                thread.Start();
            }
        }

        return Task.CompletedTask;
    }

    /// <summary>
    /// 진행 중인 HTTP 호출을 취소하고 스레드가 끝나길 기다린다. 정상 종료의 저장·반납은 이보다 먼저 도는
    /// 종료 처리기(<c>DrainAsync</c>)가 마친다 — 그동안은 이 스레드들이 살아 있다.
    /// </summary>
    public Task StopAsync(CancellationToken cancellationToken)
    {
        _stopping.Cancel();

        foreach (var thread in _threads)
        {
            thread.Join();
        }

        return Task.CompletedTask;
    }

    public void Dispose()
    {
        _stopping.Dispose();

        foreach (var lane in new[] { _admission, _save, _content })
        {
            foreach (var queue in lane.Queues)
            {
                queue.Dispose();
            }
        }
    }

    private void Consume(BlockingCollection<Action> queue)
    {
        try
        {
            foreach (var job in queue.GetConsumingEnumerable(_stopping.Token))
            {
                job();
            }
        }
        catch (OperationCanceledException) when (_stopping.IsCancellationRequested) { }
    }

    /// <summary>
    /// 요청 하나를 맡긴다. 결과는 성공이든 실패든 반드시 <paramref name="done"/> 으로 로직 스레드에 돌아간다 —
    /// 돌아가지 않으면 그 결과를 기다리던 처리(퇴장·전이·거래)가 영영 끝나지 않는다.
    /// 줄이 가득 찼으면 맡기지 않고 "결과 모름"(<paramref name="unavailable"/>)으로 곧바로 돌려준다.
    /// </summary>
    private void Enqueue<T>(DbLane lane, long characterId, Func<CancellationToken, T> call, T unavailable, Action<T> done)
    {
        // 줄을 건너면 실행 흐름이 끊긴다. 추적 문맥을 여기서 캡처해 DB 스레드에서 되살린다.
        // 이것이 없으면 DBWorker 호출이 새 트레이스로 시작해 입장 요청이 Gateway부터 이어지지 않고, 로그의 상관 ID도 끊긴다.
        var caller = Activity.Current;
        if (LaneOf(lane).TryAdd(characterId, () =>
            {
                var result = Run(call, unavailable, caller);
                _logic.Post(() => done(result));
            }))
        {
            return;
        }

        _metrics.DbQueueRejected(lane);
        _logic.Post(() => done(unavailable));
    }

    private T Run<T>(Func<CancellationToken, T> call, T unavailable, Activity? caller)
    {
        var previous = Activity.Current;
        Activity.Current = caller;
        try
        {
            return call(_stopping.Token);
        }
        catch (Exception exception) when (!_stopping.IsCancellationRequested)
        {
            // 예상하지 못한 실패(응답 해석 오류 등)도 "결과 모름"으로 돌려준다. 반영됐는지 알 수 없기는 마찬가지다.
            _logger.LogError(exception, "Field DB operation failed.");
            return unavailable;
        }
        finally
        {
            Activity.Current = previous;
        }
    }

    private static CharacterServiceResponse<T> Unavailable<T>(int result = (int)CharacterServiceResult.Overloaded)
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

    /// <summary>한 레인. 스레드 하나에 유한 줄 하나를 붙이고, 캐릭터 ID로 줄을 고른다.</summary>
    private sealed class Lane(DbLane name, int workers, int capacityPerWorker)
    {
        public string Name { get; } = name.ToString().ToLowerInvariant();

        public BlockingCollection<Action>[] Queues { get; } = Enumerable.Range(0, workers)
            .Select(_ => new BlockingCollection<Action>(new ConcurrentQueue<Action>(), capacityPerWorker))
            .ToArray();

        public int Count => Queues.Sum(queue => queue.Count);

        public bool TryAdd(long characterId, Action job)
            => Queues[(int)((ulong)characterId % (ulong)Queues.Length)].TryAdd(job);
    }
}
