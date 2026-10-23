namespace NPCServer.Infrastructure;
using SharedProtocol;

/// <summary>
/// DBWorker 호출. 모든 요청이 <b>맵 번호</b>를 함께 보낸다 — NPC 소유권의 단위가 월드에서 맵으로 내려갔다.
/// </summary>
public sealed class DbWorkerClient(HttpClient http, NpcOptions options, ILogger<DbWorkerClient> logger)
{
    private async Task<CharacterServiceResponse<T>> Post<T>(string action, object payload, CancellationToken token)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, $"internal/npcs/{action}") { Content = JsonContent.Create(payload) };
            request.Headers.Add(InternalSecurity.KeyHeader, options.InternalKey);
            request.Headers.Add(InternalSecurity.CallerHeader, "npc");
            using var response = await http.SendAsync(request, token);
            return response.IsSuccessStatusCode
                ? await response.Content.ReadFromJsonAsync<CharacterServiceResponse<T>>(cancellationToken: token) ?? new() { Result = 7 }
                : new() { Result = 7 };
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception exception)
        {
            logger.LogError(exception, "[DbWorkerClient.Post] DBWorker call failed. Action: {Action}", action);
            return new() { Result = 7 };
        }
    }

    private NpcLeaseRequest Lease(int mapId, string owner, long epoch = 0) => new()
    {
        WorldId = options.WorldId,
        MapId = mapId,
        RequestId = Guid.NewGuid().ToString("N"),
        OwnerId = owner,
        OwnerEpoch = epoch,
    };

    public Task<CharacterServiceResponse<NpcOwnerData>> Acquire(int mapId, string owner, CancellationToken token)
        => Post<NpcOwnerData>("acquire", Lease(mapId, owner), token);

    public Task<CharacterServiceResponse<NpcLoadData>> Load(int mapId, string owner, long epoch, CancellationToken token)
        => Post<NpcLoadData>("load", Lease(mapId, owner, epoch), token);

    public Task<CharacterServiceResponse<NpcOwnerData>> Renew(int mapId, string owner, long epoch, CancellationToken token)
        => Post<NpcOwnerData>("renew", Lease(mapId, owner, epoch), token);

    public Task<CharacterServiceResponse<NpcSaveData>> Save(int mapId, string owner, long epoch, List<NpcStateData> npcs, CancellationToken token)
        => Post<NpcSaveData>("save", new NpcSaveRequest
        {
            WorldId = options.WorldId,
            MapId = mapId,
            RequestId = Guid.NewGuid().ToString("N"),
            OwnerId = owner,
            OwnerEpoch = epoch,
            Npcs = npcs,
        }, token);

    public Task<CharacterServiceResponse<object>> Release(int mapId, string owner, long epoch, CancellationToken token)
        => Post<object>("release", Lease(mapId, owner, epoch), token);
}
