using NPCServer.Infrastructure;
using SharedProtocol;
using SharedWorld;

namespace NPCServer.Simulation;

public enum NpcLoopStatus { Starting, Running, Standby, Faulted }

/// <summary>
/// 맵 owner lease를 잡고 <b>Field가 맡지 않은 맵</b>의 NPC만 순찰시키고 위치를 저장한다.
/// 활성 맵의 NPC는 FieldServer가 자기 틱 안에서 소유하므로 여기서는 손대지 않는다(G05).
/// 예전에는 이 루프가 전 맵의 HP까지 소유해 공격 한 번마다 Field↔NPC HTTP 왕복이 있었다.
///
/// 임대 단위가 <b>월드에서 맵으로</b> 내려갔다(X02). 예전에는 행이 하나뿐인 <c>NpcWorldLease</c> 라
/// 한 월드의 NPC 를 프로세스 하나가 전부 맡거나 아무것도 못 맡거나 둘 중 하나였고, 그래서
/// NPCServer 는 월드당 1대가 강제였다. 지금은 맵마다 따로 다투므로 여러 대가 맵을 나눠 맡고,
/// 한 대가 죽으면 그 맵만 남은 대가 가져간다.
/// </summary>
public sealed class NpcLoop(DbWorkerClient db, NpcOptions options, TimeProvider time, NpcMetrics metrics, ILogger<NpcLoop> log) : BackgroundService
{
    private static readonly TimeSpan MinRetryDelay = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan MaxRetryDelay = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan LoopPeriod = TimeSpan.FromMilliseconds(100);

    private NpcLoopStatus _status = NpcLoopStatus.Starting;

    // 맵마다 지금 상태. readiness 는 이 중 하나라도 Running 이면 준비된 것으로 본다.
    private readonly Dictionary<int, NpcLoopStatus> _mapStatus = [];
    private readonly Lock _statusGate = new();

    // 맵마다 NPC 수. 지표는 프로세스 전체 합으로 낸다.
    private readonly Dictionary<int, int> _mapNpcCount = [];

    /// <summary>
    /// 이 프로세스가 일하고 있는가. 맵 하나라도 맡고 있으면 Running 이다.
    /// 전부 남이 쥐고 있으면 Standby, 맡을 맵이 하나도 없거나 전부 실패했으면 Faulted 다.
    /// </summary>
    public NpcLoopStatus Status
    {
        get => _status;
        private set { _status = value; metrics.LeaseStatus(value); }
    }

    /// <summary>이 프로세스가 다툴 맵. Field 가 맡은 맵(G05)은 빼고, 맵 자료에 있는 나머지 전부다.</summary>
    private int[] OwnableMaps => [.. MapCatalog.MapIds.Where(mapId => !options.ActiveMapIds.Contains(mapId)).Order()];

    protected override async Task ExecuteAsync(CancellationToken token)
    {
        var owner = $"npc:{Guid.NewGuid():N}";
        var maps = OwnableMaps;
        if (maps.Length == 0)
        {
            // 맡을 맵이 하나도 없다 — 모든 맵을 Field 가 소유한 배치다(G05). 이것은 고장이 아니라 정상이므로
            // readiness 를 내리지 않는다. 다만 "왜 아무 일도 안 하는가"를 로그로 남겨 둔다.
            log.LogInformation("NPC has no map to own; every map is owned by a Field. ActiveMaps={ActiveMaps}",
                string.Join(",", options.ActiveMapIds));
            Status = NpcLoopStatus.Running;
            return;
        }

        log.LogInformation("NPC loop starting. Owner={Owner} Maps={Maps}", owner, string.Join(",", maps));
        await Task.WhenAll(maps.Select(mapId => RunMapAsync(mapId, owner, token)));
    }

    private async Task RunMapAsync(int mapId, string owner, CancellationToken token)
    {
        var retryDelay = MinRetryDelay;
        while (!token.IsCancellationRequested)
        {
            try
            {
                var progressed = await RunCycleAsync(mapId, owner, token);
                if (progressed) retryDelay = MinRetryDelay;
                await Task.Delay(retryDelay, token);
                if (!progressed) retryDelay = Backoff(retryDelay);
            }
            catch (OperationCanceledException) { return; }
        }
    }

    // 한 사이클은 lease 획득부터 시작한다. 진행하지 못했으면 false를 돌려 다음 대기를 늘린다.
    private async Task<bool> RunCycleAsync(int mapId, string owner, CancellationToken token)
    {
        var acquired = await db.Acquire(mapId, owner, token);
        if (acquired.Result == (int)CharacterServiceResult.Busy)
        {
            if (StatusOf(mapId) != NpcLoopStatus.Standby) log.LogInformation("NPC lease is unavailable. Map={MapId} Waiting on standby.", mapId);
            SetStatus(mapId, NpcLoopStatus.Standby);
            return true;
        }
        if (acquired.Result != 0 || acquired.Data is null) { SetStatus(mapId, NpcLoopStatus.Faulted); log.LogError("NPC lease acquire failed. Map={MapId} Result={Result}", mapId, acquired.Result); return false; }
        var epoch = acquired.Data.OwnerEpoch;
        try
        {
            var loaded = await db.Load(mapId, owner, epoch, token);
            if (loaded.Result != 0 || loaded.Data is null) { SetStatus(mapId, NpcLoopStatus.Faulted); log.LogError("NPC spawn load failed. Map={MapId} Result={Result}", mapId, loaded.Result); return false; }
            var npcs = loaded.Data.Npcs
                .Where(npc => MapCatalog.IsWalkable(npc.MapId, npc.PositionX, npc.PositionY) && MapCatalog.IsWalkable(npc.MapId, npc.SpawnX, npc.SpawnY) && MapCatalog.IsWalkable(npc.MapId, npc.PatrolX, npc.PatrolY))
                .Select(npc => new NpcState(npc)).ToList();
            SetNpcCount(mapId, npcs.Count);
            SetStatus(mapId, NpcLoopStatus.Running);
            log.LogInformation("NPC lease acquired. Map={MapId} OwnerEpoch={OwnerEpoch} NpcCount={NpcCount}", mapId, epoch, npcs.Count);
            await SimulateAsync(mapId, owner, epoch, npcs, token);
            return true;
        }
        finally { SetNpcCount(mapId, 0); await db.Release(mapId, owner, epoch, CancellationToken.None); }
    }

    // 저장이나 lease 갱신에 실패하면 돌아가서 lease를 반납하고 다시 획득한다.
    private async Task SimulateAsync(int mapId, string owner, long epoch, List<NpcState> npcs, CancellationToken token)
    {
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
            if (time.GetUtcNow() < nextSave) continue;

            nextSave = time.GetUtcNow().AddSeconds(5);
            foreach (var group in npcs.Chunk(16))
            {
                var saved = await db.Save(mapId, owner, epoch, group.Select(npc => npc.Save()).ToList(), token);
                if (saved.Result != 0 || saved.Data is null) { SetStatus(mapId, NpcLoopStatus.Faulted); log.LogError("NPC state save failed. Map={MapId} Result={Result}", mapId, saved.Result); return; }
                foreach (var state in saved.Data.Npcs) npcs.First(npc => npc.Data.NpcId == state.NpcId).Saved(state);
            }
            var renewed = await db.Renew(mapId, owner, epoch, token);
            if (renewed.Result != 0) { SetStatus(mapId, NpcLoopStatus.Faulted); log.LogError("NPC lease renew failed. Map={MapId} Result={Result}", mapId, renewed.Result); return; }
        }
    }

    private NpcLoopStatus StatusOf(int mapId)
    {
        lock (_statusGate) return _mapStatus.TryGetValue(mapId, out var status) ? status : NpcLoopStatus.Starting;
    }

    // 맵 하나의 상태가 바뀌면 프로세스 전체 상태를 다시 정한다. 맵마다 다른 스레드가 부른다.
    private void SetStatus(int mapId, NpcLoopStatus status)
    {
        lock (_statusGate)
        {
            _mapStatus[mapId] = status;
            Status = _mapStatus.Values.Contains(NpcLoopStatus.Running) ? NpcLoopStatus.Running
                : _mapStatus.Values.Contains(NpcLoopStatus.Standby) ? NpcLoopStatus.Standby
                : NpcLoopStatus.Faulted;
        }
    }

    private void SetNpcCount(int mapId, int count)
    {
        lock (_statusGate)
        {
            _mapNpcCount[mapId] = count;
            metrics.NpcCount(_mapNpcCount.Values.Sum());
        }
    }

    private static TimeSpan Backoff(TimeSpan delay) => delay * 2 > MaxRetryDelay ? MaxRetryDelay : delay * 2;
}
