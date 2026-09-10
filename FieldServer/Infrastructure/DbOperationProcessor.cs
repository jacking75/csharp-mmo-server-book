using System.Diagnostics;
using System.Threading.Channels;
using SharedProtocol;

namespace FieldServer.Infrastructure;

// Field 루프와 DBWorker HTTP 왕복을 분리한다. 완료 결과만 호출자에게 돌려준다.
public sealed class DbOperationProcessor(DbWorkerClient client, FieldMetrics? metrics = null) : BackgroundService
{
    private readonly DbWorkerClient _client = client;
    private readonly FieldMetrics _metrics = metrics ?? new FieldMetrics();
    private readonly Channel<Func<CancellationToken, Task>> _operations = Channel.CreateBounded<Func<CancellationToken, Task>>(64);

    /// <summary>
    /// 치팅 관찰 기록을 올린다(P11). <b>이 큐를 지나지 않는다</b> —
    /// 이 큐는 캐릭터 상태를 바꾸는 요청들이 순서를 지키려고 줄을 서는 곳이고, 관찰 기록은 그 순서와
    /// 아무 상관이 없다. 여기에 끼워 넣으면 저장·보상 같은 것들이 관찰 기록 뒤에서 기다리게 된다.
    /// </summary>
    public Task<bool> ReportAnomalyAsync(AnomalyReportRequest request, CancellationToken token)
        => _client.ReportAnomalyAsync(request, token);

    public Task<CharacterServiceResponse<RuntimeData>> AcquireAsync(FieldJoinRequest request, string owner, CancellationToken token)
        => EnqueueAsync(stop => _client.AcquireAsync(request, owner, stop), Overloaded<RuntimeData>(), token);

    public Task<CharacterServiceResponse<RuntimeData>> SaveAsync(PlayerSave state, CancellationToken token)
        => EnqueueAsync(stop => _client.SaveAsync(state, stop), Overloaded<RuntimeData>(), token);

    public Task<CharacterServiceResponse<object>> ReleaseAsync(PlayerSave state, CancellationToken token)
        => EnqueueAsync(stop => _client.ReleaseAsync(state, stop), Overloaded<object>(), token);

    public Task<CharacterServiceResponse<EquipmentStateData>> LoadEquipmentAsync(int worldId, long characterId, CancellationToken token)
        => EnqueueAsync(stop => _client.LoadEquipmentAsync(worldId, characterId, stop), Overloaded<EquipmentStateData>(), token);

    public Task<CharacterServiceResponse<EquipmentStateData>> ChangeEquipmentAsync(EquipmentSaveRequest request, CancellationToken token)
        => EnqueueAsync(stop => _client.ChangeEquipmentAsync(request, stop), Overloaded<EquipmentStateData>(), token);

    public Task<CharacterServiceResponse<SkillCatalogData>> SkillsAsync(int worldId, CancellationToken token)
        => EnqueueAsync(stop => _client.SkillsAsync(worldId, stop), Overloaded<SkillCatalogData>(), token);

    public Task<CharacterServiceResponse<CombatCatalogData>> CombatCatalogAsync(int worldId, CancellationToken token)
        => EnqueueAsync(stop => _client.CombatCatalogAsync(worldId, stop), Overloaded<CombatCatalogData>(), token);

    public Task<CharacterServiceResponse<NpcSpawnCatalogData>> NpcSpawnsAsync(int worldId, IEnumerable<int> mapIds, CancellationToken token)
        => EnqueueAsync(stop => _client.NpcSpawnsAsync(worldId, mapIds, stop), Overloaded<NpcSpawnCatalogData>(), token);

    public Task<CharacterServiceResponse<CombatRewardData>> RewardAsync(CombatRewardRequest request, CancellationToken token)
        => EnqueueAsync(stop => _client.RewardAsync(request, stop), Overloaded<CombatRewardData>(), token);

    public Task<CharacterServiceResponse<object>> DiscardItemAsync(ItemDiscardRequest request, CancellationToken token)
        => EnqueueAsync(stop => _client.DiscardItemAsync(request, stop), Overloaded<object>(), token);

    // ---- 6단계 콘텐츠 (C04·C05) --------------------------------------------------------------

    public Task<CharacterServiceResponse<ShopResultData>> ShopAsync(ShopCommandRequestData request, CancellationToken token)
        => EnqueueAsync(stop => _client.ShopAsync(request, stop), Overloaded<ShopResultData>(), token);

    public Task<CharacterServiceResponse<MailListData>> MailListAsync(MailListRequestData request, CancellationToken token)
        => EnqueueAsync(stop => _client.MailListAsync(request, stop), Overloaded<MailListData>(), token);

    public Task<CharacterServiceResponse<ShopResultData>> MailClaimAsync(MailClaimRequestData request, CancellationToken token)
        => EnqueueAsync(stop => _client.MailClaimAsync(request, stop), Overloaded<ShopResultData>(), token);

    public Task<CharacterServiceResponse<object>> TradeSettleAsync(TradeSettleRequestData request, CancellationToken token)
        => EnqueueAsync(stop => _client.TradeSettleAsync(request, stop), Overloaded<object>(), token);

    public Task<CharacterServiceResponse<QuestListData>> QuestListAsync(QuestListRequestData request, CancellationToken token)
        => EnqueueAsync(stop => _client.QuestListAsync(request, stop), Overloaded<QuestListData>(), token);

    public Task<CharacterServiceResponse<QuestCommandResultData>> QuestAcceptAsync(QuestCommandRequestData request, CancellationToken token)
        => EnqueueAsync(stop => _client.QuestAcceptAsync(request, stop), Overloaded<QuestCommandResultData>(), token);

    public Task<CharacterServiceResponse<QuestCommandResultData>> QuestCompleteAsync(QuestCommandRequestData request, CancellationToken token)
        => EnqueueAsync(stop => _client.QuestCompleteAsync(request, stop), Overloaded<QuestCommandResultData>(), token);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var operation in _operations.Reader.ReadAllAsync(stoppingToken)) await operation(stoppingToken);
    }

    private async Task<T> EnqueueAsync<T>(Func<CancellationToken, Task<T>> operation, T overloaded, CancellationToken token)
    {
        // 큐를 건너면 호출자의 실행 흐름이 끊긴다. 추적 문맥을 여기서 캡처해 배경 루프에서 되살린다.
        // 이것이 없으면 DBWorker 호출이 새 트레이스로 시작해 입장 요청이 Gateway부터 이어지지 않고, 로그의 상관 ID도 끊긴다.
        var caller = Activity.Current;
        var completion = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!_operations.Writer.TryWrite(async stop =>
        {
            var previous = Activity.Current;
            Activity.Current = caller;
            try { completion.TrySetResult(await operation(stop)); }
            catch (Exception exception) { completion.TrySetException(exception); }
            finally { Activity.Current = previous; }
        }))
        {
            _metrics.DbQueueRejected();
            return overloaded;
        }
        return await completion.Task.WaitAsync(token);
    }

    private static CharacterServiceResponse<T> Overloaded<T>()
        => new() { Result = (int)CharacterServiceResult.Overloaded };
}
