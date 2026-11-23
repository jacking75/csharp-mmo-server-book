using System.Collections.Concurrent;
using NPCServer.Infrastructure;
using SharedProtocol;
using SharedWorld;

namespace NPCServer.Simulation;

public enum NpcLoopStatus { Starting, Running, Standby, Faulted }

/// <summary>
/// 맵 owner lease를 잡고 <b>Field가 맡지 않은 맵</b>의 NPC만 순찰시키고 위치를 저장한다.
/// 활성 맵의 NPC는 FieldServer가 자기 틱 안에서 소유하므로 여기서는 손대지 않는다.
/// 예전에는 이 루프가 전 맵의 HP까지 소유해 공격 한 번마다 Field↔NPC HTTP 왕복이 있었다.
///
/// 임대 단위가 <b>월드에서 맵으로</b> 내려갔다. 예전에는 행이 하나뿐인 <c>NpcWorldLease</c> 라
/// 한 월드의 NPC 를 프로세스 하나가 전부 맡거나 아무것도 못 맡거나 둘 중 하나였고, 그래서
/// NPCServer 는 월드당 1대가 강제였다. 지금은 맵마다 따로 다투므로 여러 대가 맵을 나눠 맡고,
/// 한 대가 죽으면 그 맵만 남은 대가 가져간다.
///
/// 스레드는 둘이다. FieldServer와 같은 방식이며 async/await를 쓰지 않는다.
///   * 로직 스레드 — 맵마다 상태(대기·획득 중·순찰 중)를 들고 100ms마다 순찰을 돌린다. DB가 필요하면 DB 스레드에 맡기고 기다리지 않는다.
///   * DB 스레드 — 맡은 DBWorker 호출을 차례로 동기 처리하고, 결과를 로직 스레드의 큐에 넣는다. 로직 스레드는 그것을 꺼내 하던 일을 이어 간다.
/// 맵 상태를 만지는 것은 로직 스레드뿐이라 잠금이 없다. 저장이 DBWorker를 기다리는 동안에도 순찰은 멈추지 않는다.
/// </summary>
public sealed class NpcLoop(DbWorkerClient db, NpcOptions options, TimeProvider time, NpcMetrics metrics, ILogger<NpcLoop> log) : IHostedService, IDisposable
{
    private static readonly TimeSpan MinRetryDelay = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan MaxRetryDelay = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan LoopPeriod = TimeSpan.FromMilliseconds(100);
    private static readonly TimeSpan SaveInterval = TimeSpan.FromSeconds(5);

    private readonly string _owner = $"npc:{Guid.NewGuid():N}";
    private readonly CancellationTokenSource _stopping = new();
    // 로직 스레드가 꺼내는 줄. DB 스레드가 결과를 넣는다.
    private readonly ConcurrentQueue<Action> _logic = new();
    private readonly AutoResetEvent _logicArrived = new(false);
    // DB 스레드가 꺼내는 줄. 로직 스레드가 DBWorker 호출을 넣는다.
    private readonly BlockingCollection<Action> _dbJobs = new();
    private readonly List<MapOwnership> _maps = [];
    private Thread? _logicThread;
    private Thread? _dbThread;
    private volatile NpcLoopStatus _status = NpcLoopStatus.Starting;

    /// <summary>
    /// 이 프로세스가 일하고 있는가. 맵 하나라도 맡고 있으면 Running 이다.
    /// 전부 남이 쥐고 있으면 Standby, 맡을 맵이 하나도 없거나 전부 실패했으면 Faulted 다.
    /// 쓰는 것은 로직 스레드, 읽는 것은 헬스체크다.
    /// </summary>
    public NpcLoopStatus Status
    {
        get => _status;
        private set { _status = value; metrics.LeaseStatus(value); }
    }

    /// <summary>이 프로세스가 다툴 맵. Field 가 맡은 맵은 빼고, 맵 자료에 있는 나머지 전부다.</summary>
    private int[] OwnableMaps => [.. MapCatalog.MapIds.Where(mapId => !options.ActiveMapIds.Contains(mapId)).Order()];

    public Task StartAsync(CancellationToken cancellationToken)
    {
        var maps = OwnableMaps;
        if (maps.Length == 0)
        {
            // 맡을 맵이 하나도 없다 — 모든 맵을 Field 가 소유한 배치다. 이것은 고장이 아니라 정상이므로
            // readiness 를 내리지 않는다. 다만 "왜 아무 일도 안 하는가"를 로그로 남겨 둔다.
            log.LogInformation("NPC has no map to own; every map is owned by a Field. ActiveMaps={ActiveMaps}",
                string.Join(",", options.ActiveMapIds));
            Status = NpcLoopStatus.Running;
            return Task.CompletedTask;
        }

        log.LogInformation("NPC loop starting. Owner={Owner} Maps={Maps}", _owner, string.Join(",", maps));
        _maps.AddRange(maps.Select(mapId => new MapOwnership(mapId)));
        _dbThread = new Thread(RunDb) { IsBackground = true, Name = "npc-db" };
        _logicThread = new Thread(RunLogic) { IsBackground = true, Name = "npc-logic" };
        _dbThread.Start();
        _logicThread.Start();
        return Task.CompletedTask;
    }

    /// <summary>
    /// 로직 스레드를 먼저 멈춰 새 획득이 시작되지 않게 하고, 쥐고 있던 lease를 반납한 뒤 DB 스레드를 멈춘다.
    /// 반납하지 않으면 다른 인스턴스가 lease 만료까지 그 맵을 가져가지 못한다.
    /// </summary>
    public Task StopAsync(CancellationToken cancellationToken)
    {
        if (_logicThread is null) return Task.CompletedTask;
        _stopping.Cancel();
        _logicArrived.Set();
        _logicThread.Join();
        foreach (var map in _maps.Where(map => map.Held))
            db.Release(map.MapId, _owner, map.Epoch, CancellationToken.None);
        _dbThread!.Join();
        return Task.CompletedTask;
    }

    public void Dispose()
    {
        _stopping.Dispose();
        _logicArrived.Dispose();
        _dbJobs.Dispose();
    }

    /// <summary>
    /// 로직 스레드의 본체. DB 결과는 들어오는 즉시 처리하고, 100ms마다 맵을 한 번씩 돈다.
    /// 할 일이 없으면 다음 순찰까지 남은 시간만큼 기다리되, 그 사이 DB 결과가 들어오면 바로 깨어난다.
    /// </summary>
    private void RunLogic()
    {
        var period = (long)(LoopPeriod.TotalSeconds * time.TimestampFrequency);
        var nextTickAt = time.GetTimestamp();
        var previousTickAt = 0L;
        while (!_stopping.IsCancellationRequested)
        {
            while (_logic.TryDequeue(out var work)) Run(work);

            var now = time.GetTimestamp();
            if (now >= nextTickAt)
            {
                // 밀린 정도는 "직전 시작부터 이번 시작까지 - 주기"로 잰다. 음수는 밀린 것이 아니므로 0으로 본다.
                var delay = previousTickAt == 0 ? TimeSpan.Zero : time.GetElapsedTime(previousTickAt, now) - LoopPeriod;
                previousTickAt = now;
                metrics.LoopDelay(delay > TimeSpan.Zero ? delay : TimeSpan.Zero);
                foreach (var map in _maps) Run(() => Tick(map));
                // 밀렸으면 몰아서 따라잡지 않고 지금부터 한 주기 뒤로 잡는다.
                nextTickAt += period;
                if (nextTickAt <= now) nextTickAt = now + period;
            }

            var untilNextTick = time.GetElapsedTime(time.GetTimestamp(), nextTickAt);
            if (untilNextTick > TimeSpan.Zero) _logicArrived.WaitOne(untilNextTick);
        }
    }

    // 맵 하나의 예외가 로직 스레드를 죽이면 모든 맵이 멈춘다. 로그를 남기고 계속 돈다.
    private void Run(Action work)
    {
        try { work(); }
        catch (Exception exception) { log.LogError(exception, "NPC logic work failed. The loop continues."); }
    }

    private void RunDb()
    {
        try
        {
            foreach (var job in _dbJobs.GetConsumingEnumerable(_stopping.Token)) job();
        }
        catch (OperationCanceledException) when (_stopping.IsCancellationRequested) { }
    }

    /// <summary>DBWorker 호출을 DB 스레드에 맡긴다. 결과는 로직 스레드로 돌아와 <paramref name="done"/>에서 이어진다.</summary>
    private void Db<T>(Func<CancellationToken, T> call, Action<T> done)
        => _dbJobs.Add(() =>
        {
            var result = call(_stopping.Token);
            _logic.Enqueue(() => done(result));
            _logicArrived.Set();
        });

    /// <summary>맵 하나의 한 주기. 상태에 따라 lease 획득을 시작하거나 순찰을 돌리고 저장 시각이면 저장을 맡긴다.</summary>
    private void Tick(MapOwnership map)
    {
        switch (map.Phase)
        {
            case MapPhase.Waiting when time.GetTimestamp() >= map.NextAttemptAt:
                Acquire(map);
                break;
            case MapPhase.Patrolling:
                foreach (var npc in map.Npcs) npc.Tick();
                // 저장·lease 갱신 주기는 "몇 시에 했는가"라 벽시계로 잡는다. 앞 저장이 끝나지 않았으면 겹쳐 보내지 않는다.
                if (!map.Saving && time.GetUtcNow() >= map.NextSave) BeginSave(map);
                break;
        }
    }

    // 한 사이클은 lease 획득부터 시작한다.
    private void Acquire(MapOwnership map)
    {
        map.Phase = MapPhase.Acquiring;
        Db(token => db.Acquire(map.MapId, _owner, token), acquired =>
        {
            if (acquired.Result == (int)CharacterServiceResult.Busy)
            {
                if (map.Status != NpcLoopStatus.Standby) log.LogInformation("NPC lease is unavailable. Map={MapId} Waiting on standby.", map.MapId);
                SetStatus(map, NpcLoopStatus.Standby);
                WaitAndRetry(map, progressed: true);
                return;
            }
            if (acquired.Result != 0 || acquired.Data is null)
            {
                SetStatus(map, NpcLoopStatus.Faulted);
                log.LogError("NPC lease acquire failed. Map={MapId} Result={Result}", map.MapId, acquired.Result);
                WaitAndRetry(map, progressed: false);
                return;
            }

            map.Held = true;
            map.Epoch = acquired.Data.OwnerEpoch;
            Db(token => db.Load(map.MapId, _owner, map.Epoch, token), loaded =>
            {
                if (loaded.Result != 0 || loaded.Data is null)
                {
                    SetStatus(map, NpcLoopStatus.Faulted);
                    log.LogError("NPC spawn load failed. Map={MapId} Result={Result}", map.MapId, loaded.Result);
                    Release(map);
                    WaitAndRetry(map, progressed: false);
                    return;
                }

                map.Npcs = loaded.Data.Npcs
                    .Where(npc => MapCatalog.IsWalkable(npc.MapId, npc.PositionX, npc.PositionY) && MapCatalog.IsWalkable(npc.MapId, npc.SpawnX, npc.SpawnY) && MapCatalog.IsWalkable(npc.MapId, npc.PatrolX, npc.PatrolY))
                    .Select(npc => new NpcState(npc)).ToList();
                map.NextSave = time.GetUtcNow() + SaveInterval;
                map.Phase = MapPhase.Patrolling;
                PublishNpcCount();
                SetStatus(map, NpcLoopStatus.Running);
                log.LogInformation("NPC lease acquired. Map={MapId} OwnerEpoch={OwnerEpoch} NpcCount={NpcCount}", map.MapId, map.Epoch, map.Npcs.Count);
            });
        });
    }

    /// <summary>
    /// 위치를 16마리씩 차례로 저장한 뒤 lease를 갱신한다. 저장이나 갱신에 실패하면 lease를 반납하고 다시 획득한다.
    /// 저장할 값은 지금 찍어 두고 보낸다 — 응답을 기다리는 동안 순찰이 계속되어도 보낸 값과 섞이지 않는다.
    /// </summary>
    private void BeginSave(MapOwnership map)
    {
        map.Saving = true;
        map.NextSave = time.GetUtcNow() + SaveInterval;
        SaveChunk(map, [.. map.Npcs.Chunk(16).Select(group => group.Select(npc => npc.Save()).ToList())], 0);
    }

    private void SaveChunk(MapOwnership map, List<NpcStateData>[] chunks, int index)
    {
        if (index == chunks.Length)
        {
            Db(token => db.Renew(map.MapId, _owner, map.Epoch, token), renewed =>
            {
                if (renewed.Result != 0) { Fault(map, "NPC lease renew failed.", renewed.Result); return; }
                map.Saving = false;
            });
            return;
        }

        Db(token => db.Save(map.MapId, _owner, map.Epoch, chunks[index], token), saved =>
        {
            if (saved.Result != 0 || saved.Data is null) { Fault(map, "NPC state save failed.", saved.Result); return; }
            foreach (var state in saved.Data.Npcs) map.Npcs.First(npc => npc.Data.NpcId == state.NpcId).Saved(state);
            SaveChunk(map, chunks, index + 1);
        });
    }

    // 순찰 중 저장·갱신에 실패했다. 이미 한 번 일하던 맵이므로 대기를 늘리지 않고 곧바로 다시 획득한다.
    private void Fault(MapOwnership map, string message, int result)
    {
        SetStatus(map, NpcLoopStatus.Faulted);
        log.LogError("{Message} Map={MapId} Result={Result}", message, map.MapId, result);
        Release(map);
        WaitAndRetry(map, progressed: true);
    }

    // 반납은 결과를 기다리지 않는다. DB 스레드는 맡은 순서대로 처리하므로 다음 획득보다 반드시 먼저 나간다.
    private void Release(MapOwnership map)
    {
        var epoch = map.Epoch;
        map.Held = false;
        map.Saving = false;
        map.Npcs = [];
        PublishNpcCount();
        Db(token => db.Release(map.MapId, _owner, epoch, token), _ => { });
    }

    // 진행했으면 대기를 처음으로 되돌리고, 진행하지 못했으면 이번 대기 뒤 다음 대기를 늘린다(1s→2s→4s, 최대 30s).
    private void WaitAndRetry(MapOwnership map, bool progressed)
    {
        if (progressed) map.RetryDelay = MinRetryDelay;
        map.Phase = MapPhase.Waiting;
        map.NextAttemptAt = time.GetTimestamp() + (long)(map.RetryDelay.TotalSeconds * time.TimestampFrequency);
        if (!progressed) map.RetryDelay = map.RetryDelay * 2 > MaxRetryDelay ? MaxRetryDelay : map.RetryDelay * 2;
    }

    // 맵 하나의 상태가 바뀌면 프로세스 전체 상태를 다시 정한다.
    private void SetStatus(MapOwnership map, NpcLoopStatus status)
    {
        map.Status = status;
        Status = _maps.Any(each => each.Status == NpcLoopStatus.Running) ? NpcLoopStatus.Running
            : _maps.Any(each => each.Status == NpcLoopStatus.Standby) ? NpcLoopStatus.Standby
            : NpcLoopStatus.Faulted;
    }

    private void PublishNpcCount() => metrics.NpcCount(_maps.Sum(map => map.Npcs.Count));

    private enum MapPhase { Waiting, Acquiring, Patrolling }

    /// <summary>맵 하나를 맡는 상태. 로직 스레드만 만진다.</summary>
    private sealed class MapOwnership(int mapId)
    {
        public int MapId { get; } = mapId;
        public MapPhase Phase { get; set; } = MapPhase.Waiting;
        public NpcLoopStatus Status { get; set; } = NpcLoopStatus.Starting;
        public bool Held { get; set; }
        public long Epoch { get; set; }
        public bool Saving { get; set; }
        public DateTimeOffset NextSave { get; set; }
        public long NextAttemptAt { get; set; }
        public TimeSpan RetryDelay { get; set; } = MinRetryDelay;
        public List<NpcState> Npcs { get; set; } = [];
    }
}
