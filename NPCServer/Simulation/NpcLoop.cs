using System.Net.Http.Json;
using NPCServer.Infrastructure;
using SharedProtocol;
using SharedWorld;

namespace NPCServer.Simulation;

public enum NpcLoopStatus { Starting, Running, Standby, Faulted }

public sealed class NpcLoop(DbWorkerClient db, IHttpClientFactory clients, NpcOptions options, NpcCombatQueue combat, TimeProvider time, NpcMetrics metrics, ILogger<NpcLoop> log) : BackgroundService
{
    private const int NpcMaxHp = 30;
    private static readonly TimeSpan MinRetryDelay = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan MaxRetryDelay = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan LoopPeriod = TimeSpan.FromMilliseconds(100);

    private NpcLoopStatus _status = NpcLoopStatus.Starting;

    // lease 상태는 그대로 메트릭이 된다. 대입하는 자리가 여러 곳이라 프로퍼티에서 함께 밀어 넣는다.
    public NpcLoopStatus Status
    {
        get => _status;
        private set { _status = value; metrics.LeaseStatus(value); }
    }

    protected override async Task ExecuteAsync(CancellationToken token)
    {
        var owner = $"npc:{Guid.NewGuid():N}";
        var retryDelay = MinRetryDelay;
        while (!token.IsCancellationRequested)
        {
            try
            {
                var progressed = await RunCycleAsync(owner, token);
                if (progressed) retryDelay = MinRetryDelay;
                await Task.Delay(retryDelay, token);
                if (!progressed) retryDelay = Backoff(retryDelay);
            }
            catch (OperationCanceledException) { return; }
        }
    }

    // 한 사이클은 lease 획득부터 시작한다. 진행하지 못했으면 false를 돌려 다음 대기를 늘린다.
    private async Task<bool> RunCycleAsync(string owner, CancellationToken token)
    {
        var acquired = await db.Acquire(owner, token);
        if (acquired.Result == (int)CharacterServiceResult.Busy)
        {
            if (Status != NpcLoopStatus.Standby) log.LogInformation("NPC lease is unavailable. Waiting on standby.");
            Status = NpcLoopStatus.Standby;
            return true;
        }
        if (acquired.Result != 0 || acquired.Data is null) { Status = NpcLoopStatus.Faulted; log.LogError("NPC lease acquire failed. Result={Result}", acquired.Result); return false; }
        var epoch = acquired.Data.OwnerEpoch;
        try
        {
            var loaded = await db.Load(owner, epoch, token);
            if (loaded.Result != 0 || loaded.Data is null) { Status = NpcLoopStatus.Faulted; log.LogError("NPC spawn load failed. Result={Result}", loaded.Result); return false; }
            var npcs = loaded.Data.Npcs.Where(x => MapCatalog.IsWalkable(x.MapId, x.PositionX, x.PositionY) && MapCatalog.IsWalkable(x.MapId, x.SpawnX, x.SpawnY) && MapCatalog.IsWalkable(x.MapId, x.PatrolX, x.PatrolY)).Select(x => new NpcState(x, NpcMaxHp, time)).ToList();
            metrics.NpcCount(npcs.Count);
            Status = NpcLoopStatus.Running;
            log.LogInformation("NPC lease acquired. OwnerEpoch={OwnerEpoch} NpcCount={NpcCount}", epoch, npcs.Count);
            await SimulateAsync(owner, epoch, npcs, token);
            return true;
        }
        finally { metrics.NpcCount(0); await db.Release(owner, epoch, CancellationToken.None); }
    }

    // 저장이나 lease 갱신에 실패하면 돌아가서 lease를 반납하고 다시 획득한다.
    private async Task SimulateAsync(string owner, long epoch, List<NpcState> npcs, CancellationToken token)
    {
        long sequence = 0;
        using var timer = new PeriodicTimer(LoopPeriod);
        // 저장·lease 갱신 주기는 "몇 시에 했는가"라 벽시계로 잡는다.
        var nextSave = time.GetUtcNow().AddSeconds(5);
        var previousStart = 0L;
        while (await timer.WaitForNextTickAsync(token))
        {
            // 밀린 정도는 "직전 시작부터 이번 시작까지 - 주기"로 잰다. 음수는 밀린 것이 아니므로 0으로 본다.
            var start = time.GetTimestamp();
            var delay = previousStart == 0 ? TimeSpan.Zero : time.GetElapsedTime(previousStart, start) - LoopPeriod;
            previousStart = start;
            metrics.LoopDelay(delay > TimeSpan.Zero ? delay : TimeSpan.Zero);

            foreach (var npc in npcs) npc.Tick();
            combat.Drain(npcs);
            if (time.GetUtcNow() >= nextSave)
            {
                nextSave = time.GetUtcNow().AddSeconds(5);
                foreach (var group in npcs.Chunk(16))
                {
                    var saved = await db.Save(owner, epoch, group.Select(x => x.Save()).ToList(), token);
                    if (saved.Result != 0 || saved.Data is null) { Status = NpcLoopStatus.Faulted; log.LogError("NPC state save failed. Result={Result}", saved.Result); return; }
                    foreach (var state in saved.Data.Npcs)
                        npcs.First(npc => npc.Data.NpcId == state.NpcId).Saved(state);
                }
                var renewed = await db.Renew(owner, epoch, token);
                if (renewed.Result != 0) { Status = NpcLoopStatus.Faulted; log.LogError("NPC lease renew failed. Result={Result}", renewed.Result); return; }
            }
            if (sequence % 2 == 0)
            {
                var currentSequence = sequence;
                await Task.WhenAll(options.FieldRoutes.Select(route => SendSnapshotAsync(route, owner, epoch, currentSequence, npcs, token)));
            }
            sequence++;
        }
    }

    private static TimeSpan Backoff(TimeSpan delay) => delay * 2 > MaxRetryDelay ? MaxRetryDelay : delay * 2;

    private async Task SendSnapshotAsync(FieldRoute route, string owner, long epoch, long sequence, List<NpcState> npcs, CancellationToken token)
    {
        var payload = new NpcFieldSnapshot { WorldId = options.WorldId, MapId = route.MapId, NpcInstanceId = owner, OwnerEpoch = epoch, Sequence = sequence, Npcs = npcs.Where(x => x.Data.MapId == route.MapId && x.Alive).Select(x => x.Snapshot()).ToArray() };
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(new Uri(route.Url), "internal/npcs/snapshot")) { Content = JsonContent.Create(payload) };
        request.Headers.Add("X-Npc-Key", options.InternalKey);
        try
        {
            using var response = await clients.CreateClient("fields").SendAsync(request, token);
            metrics.SnapshotSent(response.IsSuccessStatusCode ? "ok" : "rejected");
            if (!response.IsSuccessStatusCode) log.LogWarning("NPC snapshot rejected. MapId={MapId} StatusCode={StatusCode}", route.MapId, response.StatusCode);
        }
        catch (HttpRequestException exception)
        {
            metrics.SnapshotSent("failed");
            log.LogWarning(exception, "NPC snapshot delivery failed. MapId={MapId}", route.MapId);
        }
        catch (TaskCanceledException) when (!token.IsCancellationRequested)
        {
            metrics.SnapshotSent("timeout");
            log.LogWarning("NPC snapshot delivery timed out. MapId={MapId}", route.MapId);
        }
    }
}
