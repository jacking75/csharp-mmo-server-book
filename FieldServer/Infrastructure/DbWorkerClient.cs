using System.Net.Http.Json;
using SharedObservability;
using SharedProtocol;

namespace FieldServer.Infrastructure;

public sealed class DbWorkerClient(HttpClient client, FieldOptions options)
{
    private readonly HttpClient _client = client;
    private readonly FieldOptions _options = options;

    public async Task<CharacterServiceResponse<RuntimeData>> AcquireAsync(FieldJoinRequest join, string owner, CancellationToken token)
        => await PostAsync<RuntimeData>("acquire", new RuntimeAcquireRequest { WorldId = join.WorldId, RequestId = Guid.NewGuid().ToString("N"), CharacterId = join.CharacterId, OwnerId = owner }, token);

    public async Task<CharacterServiceResponse<RuntimeData>> SaveAsync(PlayerSave state, CancellationToken token)
        => await PostAsync<RuntimeData>("save", new RuntimeSaveRequest { WorldId = state.WorldId, RequestId = Guid.NewGuid().ToString("N"), CharacterId = state.CharacterId, OwnerId = state.OwnerId, OwnerEpoch = state.OwnerEpoch, ExpectedVersion = state.Version, MapId = state.MapId, PositionX = state.X, PositionY = state.Y, Hp = state.Hp, DeadAtUnixMs = state.DeadAtUnixMs }, token);

    public Task<CharacterServiceResponse<object>> ReleaseAsync(PlayerSave state, CancellationToken token)
        => PostAsync<object>("release", new RuntimeLeaseRequest { WorldId = state.WorldId, RequestId = Guid.NewGuid().ToString("N"), CharacterId = state.CharacterId, OwnerId = state.OwnerId, OwnerEpoch = state.OwnerEpoch }, token);

    public Task<CharacterServiceResponse<EquipmentStateData>> LoadEquipmentAsync(int worldId, long characterId, CancellationToken token)
        => PostRequestAsync<EquipmentStateData>("internal/equipment/load", new EquipmentLoadRequest { WorldId = worldId, CharacterId = characterId }, token);

    public Task<CharacterServiceResponse<EquipmentStateData>> ChangeEquipmentAsync(EquipmentSaveRequest request, CancellationToken token)
        => PostRequestAsync<EquipmentStateData>("internal/equipment/change", request, token);

    public Task<CharacterServiceResponse<SkillCatalogData>> SkillsAsync(int worldId, CancellationToken token)
        => PostRequestAsync<SkillCatalogData>("internal/skills/list", new SkillCatalogRequest { WorldId = worldId }, token);

    public Task<CharacterServiceResponse<CombatCatalogData>> CombatCatalogAsync(int worldId, CancellationToken token)
        => PostRequestAsync<CombatCatalogData>("internal/combat/catalog", new CombatCatalogRequest { WorldId = worldId }, token);

    public Task<CharacterServiceResponse<NpcSpawnCatalogData>> NpcSpawnsAsync(int worldId, IEnumerable<int> mapIds, CancellationToken token)
        => PostRequestAsync<NpcSpawnCatalogData>("internal/npcs/spawns", new NpcSpawnCatalogRequest { WorldId = worldId, MapIds = [.. mapIds] }, token);

    public Task<CharacterServiceResponse<CombatRewardData>> RewardAsync(CombatRewardRequest request, CancellationToken token)
        => PostRequestAsync<CombatRewardData>("internal/combat/reward", request, token);

    public Task<CharacterServiceResponse<object>> DiscardItemAsync(ItemDiscardRequest request, CancellationToken token)
        => PostRequestAsync<object>("internal/items/discard", request, token);

    // ---- 6단계 콘텐츠 (C04·C05) --------------------------------------------------------------
    // 캐릭터의 골드·인벤토리를 건드리는 요청은 전부 Field 를 지난다. writer lease 를 쥔 곳이 Field 이기 때문이다.

    public Task<CharacterServiceResponse<ShopResultData>> ShopAsync(ShopCommandRequestData request, CancellationToken token)
        => PostRequestAsync<ShopResultData>("internal/shop/command", request, token);

    public Task<CharacterServiceResponse<MailListData>> MailListAsync(MailListRequestData request, CancellationToken token)
        => PostRequestAsync<MailListData>("internal/mail/list", request, token);

    public Task<CharacterServiceResponse<ShopResultData>> MailClaimAsync(MailClaimRequestData request, CancellationToken token)
        => PostRequestAsync<ShopResultData>("internal/mail/claim", request, token);

    public Task<CharacterServiceResponse<object>> TradeSettleAsync(TradeSettleRequestData request, CancellationToken token)
        => PostRequestAsync<object>("internal/trade/settle", request, token);

    public Task<CharacterServiceResponse<QuestListData>> QuestListAsync(QuestListRequestData request, CancellationToken token)
        => PostRequestAsync<QuestListData>("internal/quests/list", request, token);

    public Task<CharacterServiceResponse<QuestCommandResultData>> QuestAcceptAsync(QuestCommandRequestData request, CancellationToken token)
        => PostRequestAsync<QuestCommandResultData>("internal/quests/accept", request, token);

    public Task<CharacterServiceResponse<QuestCommandResultData>> QuestCompleteAsync(QuestCommandRequestData request, CancellationToken token)
        => PostRequestAsync<QuestCommandResultData>("internal/quests/complete", request, token);

    /// <summary>DBWorker 프로세스가 응답하는지만 본다. Field의 readiness(M03)가 읽는다. 헬스체크 경로에는 내부 키가 필요 없다.</summary>
    public async Task<bool> IsReachableAsync(CancellationToken token)
    {
        using var response = await _client.GetAsync(GameServerHealthChecks.LivePath, token);
        return response.IsSuccessStatusCode;
    }

    /// <summary>
    /// 사람답지 않은 조작을 봤다고 알린다(P11). 게임 루프를 멈추지 않도록 결과를 기다리지 않는다 —
    /// 이 보고가 늦거나 실패해도 게임은 그대로 돌아야 한다. 실패는 부르는 쪽이 로그로 남긴다.
    /// </summary>
    public Task<bool> ReportAnomalyAsync(AnomalyReportRequest request, CancellationToken token)
        => PostOkAsync("internal/anomaly/report", request, token);

    private async Task<bool> PostOkAsync(string path, object payload, CancellationToken token)
    {
        try
        {
            using var message = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(payload) };
            message.Headers.Add(InternalSecurity.KeyHeader, _options.DbWorkerInternalKey);
            message.Headers.Add(InternalSecurity.CallerHeader, "field");
            using var response = await _client.SendAsync(message, token);
            return response.IsSuccessStatusCode;
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException) { return false; }
    }

    private async Task<CharacterServiceResponse<T>> PostAsync<T>(string action, object payload, CancellationToken token)
        => await PostRequestAsync<T>($"internal/runtime/{action}", payload, token);

    private async Task<CharacterServiceResponse<T>> PostRequestAsync<T>(string path, object payload, CancellationToken token)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(payload) };
            request.Headers.Add(InternalSecurity.KeyHeader, _options.DbWorkerInternalKey);
            request.Headers.Add(InternalSecurity.CallerHeader, "field");
            using var response = await _client.SendAsync(request, token);
            return response.IsSuccessStatusCode ? await response.Content.ReadFromJsonAsync<CharacterServiceResponse<T>>(cancellationToken: token) ?? new() { Result = (int)CharacterServiceResult.DatabaseFailure } : new() { Result = (int)CharacterServiceResult.DatabaseFailure };
        }
        catch (HttpRequestException) { return new() { Result = (int)CharacterServiceResult.DatabaseFailure }; }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { return new() { Result = (int)CharacterServiceResult.DatabaseFailure }; }
    }
}

public sealed record PlayerSave(int WorldId, long CharacterId, string OwnerId, long OwnerEpoch, long Version, int MapId, float X, float Y, int Hp, long DeadAtUnixMs);
