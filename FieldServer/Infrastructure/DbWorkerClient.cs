using System.Net.Http.Json;
using System.Text.Json;
using SharedObservability;
using SharedProtocol;

namespace FieldServer.Infrastructure;

public sealed class DbWorkerClient(HttpClient client, FieldOptions options)
{
    private readonly HttpClient _client = client;
    private readonly FieldOptions _options = options;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public CharacterServiceResponse<RuntimeData> Acquire(FieldJoinRequest join, string owner, CancellationToken token)
        => PostRuntime<RuntimeData>("acquire", new RuntimeAcquireRequest
        {
            WorldId = join.WorldId,
            RequestId = Guid.NewGuid().ToString("N"),
            CharacterId = join.CharacterId,
            OwnerId = owner,
        }, token);

    public CharacterServiceResponse<RuntimeData> Save(PlayerSave state, CancellationToken token)
        => PostRuntime<RuntimeData>("save", new RuntimeSaveRequest
        {
            WorldId = state.WorldId,
            RequestId = state.RequestId,
            CharacterId = state.CharacterId,
            OwnerId = state.OwnerId,
            OwnerEpoch = state.OwnerEpoch,
            ExpectedVersion = state.Version,
            MapId = state.MapId,
            PositionX = state.X,
            PositionY = state.Y,
            Hp = state.Hp,
            DeadAtUnixMs = state.DeadAtUnixMs,
        }, token);

    public CharacterServiceResponse<object> Release(PlayerSave state, CancellationToken token)
        => PostRuntime<object>("release", new RuntimeLeaseRequest
        {
            WorldId = state.WorldId,
            RequestId = Guid.NewGuid().ToString("N"),
            CharacterId = state.CharacterId,
            OwnerId = state.OwnerId,
            OwnerEpoch = state.OwnerEpoch,
        }, token);

    public CharacterServiceResponse<EquipmentStateData> LoadEquipment(int worldId, long characterId, CancellationToken token)
        => Post<EquipmentStateData>(
            "internal/equipment/load", new EquipmentLoadRequest { WorldId = worldId, CharacterId = characterId }, token);

    public CharacterServiceResponse<EquipmentStateData> ChangeEquipment(EquipmentSaveRequest request, CancellationToken token)
        => Post<EquipmentStateData>("internal/equipment/change", request, token);

    public CharacterServiceResponse<SkillCatalogData> Skills(int worldId, CancellationToken token)
        => Post<SkillCatalogData>("internal/skills/list", new SkillCatalogRequest { WorldId = worldId }, token);

    public CharacterServiceResponse<CombatCatalogData> CombatCatalog(int worldId, CancellationToken token)
        => Post<CombatCatalogData>("internal/combat/catalog", new CombatCatalogRequest { WorldId = worldId }, token);

    public CharacterServiceResponse<NpcSpawnCatalogData> NpcSpawns(int worldId, IEnumerable<int> mapIds, CancellationToken token)
        => Post<NpcSpawnCatalogData>("internal/npcs/spawns", new NpcSpawnCatalogRequest { WorldId = worldId, MapIds = [.. mapIds] }, token);

    public CharacterServiceResponse<ItemCatalogData> ItemCatalog(int worldId, CancellationToken token)
        => Post<ItemCatalogData>("internal/items/catalog", new ItemCatalogRequest { WorldId = worldId }, token);

    public CharacterServiceResponse<ItemIdBlockData> ReserveItemIds(int worldId, int count, CancellationToken token)
        => Post<ItemIdBlockData>("internal/items/reserve-ids", new ItemIdReserveRequest { WorldId = worldId, Count = count }, token);

    public CharacterServiceResponse<CombatRewardData> Reward(CombatRewardRequest request, CancellationToken token)
        => Post<CombatRewardData>("internal/combat/reward", request, token);

    public CharacterServiceResponse<object> DiscardItem(ItemDiscardRequest request, CancellationToken token)
        => Post<object>("internal/items/discard", request, token);

    // ---- 6단계 콘텐츠 --------------------------------------------------------------
    // 상점·우편·거래의 응답은 EconomyResult 번호를 쓴다. Field가 DB에 닿지 못해 스스로 만드는 실패는
    // CharacterServiceResult(7·8)가 아니라 EconomyResult.Unavailable로 돌려준다. 같은 숫자를 다른 뜻으로 읽으면
    // 클라이언트가 "불확실하니 같은 요청으로 다시 확인한다"를 "끝난 실패"로 받아 새 CommandId로 이중 구매한다.
    internal const int EconomyUnavailable = (int)EconomyResult.Unavailable;
    // 캐릭터의 골드·인벤토리를 건드리는 요청은 전부 Field 를 지난다. writer lease 를 쥔 곳이 Field 이기 때문이다.

    public CharacterServiceResponse<ShopResultData> Shop(ShopCommandRequestData request, CancellationToken token)
        => Post<ShopResultData>("internal/shop/command", request, token, EconomyUnavailable);

    public CharacterServiceResponse<MailListData> MailList(MailListRequestData request, CancellationToken token)
        => Post<MailListData>("internal/mail/list", request, token, EconomyUnavailable);

    public CharacterServiceResponse<ShopResultData> MailClaim(MailClaimRequestData request, CancellationToken token)
        => Post<ShopResultData>("internal/mail/claim", request, token, EconomyUnavailable);

    public CharacterServiceResponse<object> TradeSettle(TradeSettleRequestData request, CancellationToken token)
        => Post<object>("internal/trade/settle", request, token, EconomyUnavailable);

    public CharacterServiceResponse<QuestListData> QuestList(QuestListRequestData request, CancellationToken token)
        => Post<QuestListData>("internal/quests/list", request, token);

    public CharacterServiceResponse<QuestCommandResultData> QuestAccept(QuestCommandRequestData request, CancellationToken token)
        => Post<QuestCommandResultData>("internal/quests/accept", request, token, QuestUnavailable);

    public CharacterServiceResponse<QuestCommandResultData> QuestComplete(QuestCommandRequestData request, CancellationToken token)
        => Post<QuestCommandResultData>("internal/quests/complete", request, token, QuestUnavailable);

    // 퀘스트 응답은 QuestResult 번호를 쓴다. 닿지 못한 실패를 캐릭터 서비스 번호로 돌려주면 퀘스트의 다른 실패(8=RequestConflict)와 겹친다.
    internal const int QuestUnavailable = (int)QuestResult.Unavailable;

    /// <summary>
    /// DBWorker가 일을 받을 수 있는지(readiness)를 본다. Field의 readiness가 읽는다. 헬스체크 경로에는 내부 키가 필요 없다.
    /// live는 DBWorker 프로세스가 응답하기만 하면 200이라, DBWorker의 DB가 죽어도 Field가 ready로 보였다.
    /// </summary>
    public async Task<bool> IsReachableAsync(CancellationToken token)
    {
        using var response = await _client.GetAsync(GameServerHealthChecks.ReadyPath, token);
        return response.IsSuccessStatusCode;
    }

    /// <summary>
    /// 사람답지 않은 조작을 봤다고 알린다. 동기 호출이므로 로직 스레드가 아닌 곳에서 부른다 —
    /// 이 보고가 늦거나 실패해도 게임은 그대로 돌아야 한다. 실패는 부르는 쪽이 로그로 남긴다.
    /// </summary>
    public bool ReportAnomaly(AnomalyReportRequest request)
    {
        try
        {
            using var message = new HttpRequestMessage(HttpMethod.Post, "internal/anomaly/report")
            {
                Content = JsonContent.Create(request)
            };
            message.Headers.Add(InternalSecurity.KeyHeader, _options.DbWorkerInternalKey);
            message.Headers.Add(InternalSecurity.CallerHeader, "field");
            using var response = _client.Send(message);
            return response.IsSuccessStatusCode;
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException)
        {
            return false;
        }
    }

    private CharacterServiceResponse<T> PostRuntime<T>(string action, object payload, CancellationToken token)
        => Post<T>($"internal/runtime/{action}", payload, token);

    /// <summary>
    /// DB 스레드에서 부르는 동기 호출이다. DB 스레드는 응답이 올 때까지 이 자리에서 기다리고, 그동안 로직 스레드는 다른 일을 한다.
    /// </summary>
    private CharacterServiceResponse<T> Post<T>(
        string path, object payload, CancellationToken token, int failureResult = (int)CharacterServiceResult.DatabaseFailure)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(payload) };
            request.Headers.Add(InternalSecurity.KeyHeader, _options.DbWorkerInternalKey);
            request.Headers.Add(InternalSecurity.CallerHeader, "field");
            using var response = _client.Send(request, token);
            if (!response.IsSuccessStatusCode)
            {
                return new() { Result = failureResult };
            }

            using var body = response.Content.ReadAsStream(token);
            return JsonSerializer.Deserialize<CharacterServiceResponse<T>>(body, Json) ?? new() { Result = failureResult };
        }
        catch (HttpRequestException)
        {
            return new() { Result = failureResult };
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            return new() { Result = failureResult };
        }
    }
}

/// <summary>
/// 저장 한 건. <see cref="RequestId"/>는 DBWorker 영수증의 키다. 응답이 유실되어 결과를 모를 때 <b>내용까지 같은 이 저장을</b> 같은 번호로 다시 보내면
/// 영수증이 첫 결과(새 버전 포함)를 돌려주므로 Field가 DB의 버전을 따라잡는다.
/// </summary>
public sealed record PlayerSave(
    int WorldId, long CharacterId, string OwnerId, long OwnerEpoch, long Version,
    int MapId, float X, float Y, int Hp, long DeadAtUnixMs, string RequestId);
