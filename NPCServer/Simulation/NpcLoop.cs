using System.Net.Http.Json;
using NPCServer.Infrastructure;
using SharedProtocol;
using SharedWorld;

namespace NPCServer.Simulation;

public sealed class NpcLoop(DbWorkerClient db, IHttpClientFactory clients, NpcOptions options, NpcCombatQueue combat, ILogger<NpcLoop> log) : BackgroundService
{
    private const int NpcMaxHp = 30;

    protected override async Task ExecuteAsync(CancellationToken token)
    {
        var owner = $"npc:{Guid.NewGuid():N}";
        var acquired = await db.Acquire(owner, token);
        if (acquired.Result != 0 || acquired.Data is null) { log.LogError("NPC lease acquire failed"); return; }
        var epoch = acquired.Data.OwnerEpoch;
        var loaded = await db.Load(owner, epoch, token);
        if (loaded.Result != 0 || loaded.Data is null) return;
        var npcs = loaded.Data.Npcs.Where(x => MapCatalog.IsWalkable(x.MapId, x.PositionX, x.PositionY) && MapCatalog.IsWalkable(x.MapId, x.SpawnX, x.SpawnY) && MapCatalog.IsWalkable(x.MapId, x.PatrolX, x.PatrolY)).Select(x => new NpcState(x, NpcMaxHp)).ToList();
        long sequence = 0;
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(100));
        var nextSave = DateTimeOffset.UtcNow.AddSeconds(5);
        try
        {
            while (await timer.WaitForNextTickAsync(token))
            {
                foreach (var npc in npcs) npc.Tick();
                combat.Drain(npcs);
                if (DateTimeOffset.UtcNow >= nextSave)
                {
                    nextSave = DateTimeOffset.UtcNow.AddSeconds(5);
                    foreach (var group in npcs.Chunk(16))
                    {
                        var saved = await db.Save(owner, epoch, group.Select(x => x.Save()).ToList(), token);
                        if (saved.Result != 0 || saved.Data is null) return;
                        foreach (var state in saved.Data.Npcs)
                            npcs.First(npc => npc.Data.NpcId == state.NpcId).Saved(state);
                    }
                    if ((await db.Renew(owner, epoch, token)).Result != 0) return;
                }
                if (sequence % 2 == 0)
                {
                    var currentSequence = sequence;
                    await Task.WhenAll(options.FieldRoutes.Select(route => SendSnapshotAsync(route, owner, epoch, currentSequence, npcs, token)));
                }
                sequence++;
            }
        }
        finally { await db.Release(owner, epoch, CancellationToken.None); }
    }

    private async Task SendSnapshotAsync(FieldRoute route, string owner, long epoch, long sequence, List<NpcState> npcs, CancellationToken token)
    {
        var payload = new NpcFieldSnapshot { WorldId = options.WorldId, MapId = route.MapId, NpcInstanceId = owner, OwnerEpoch = epoch, Sequence = sequence, Npcs = npcs.Where(x => x.Data.MapId == route.MapId && x.Alive).Select(x => x.Snapshot()).ToArray() };
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(new Uri(route.Url), "internal/npcs/snapshot")) { Content = JsonContent.Create(payload) };
        request.Headers.Add("X-Npc-Key", options.InternalKey);
        try
        {
            using var response = await clients.CreateClient("fields").SendAsync(request, token);
            if (!response.IsSuccessStatusCode) log.LogWarning("NPC snapshot rejected. MapId={MapId} StatusCode={StatusCode}", route.MapId, response.StatusCode);
        }
        catch (HttpRequestException exception)
        {
            log.LogWarning(exception, "NPC snapshot delivery failed. MapId={MapId}", route.MapId);
        }
        catch (TaskCanceledException) when (!token.IsCancellationRequested)
        {
            log.LogWarning("NPC snapshot delivery timed out. MapId={MapId}", route.MapId);
        }
    }
}
