using SharedProtocol;
using SharedWorld;

namespace NPCServer.Simulation;

// 맵 하나의 한살이: lease 획득 → NPC 읽기 → 순찰·저장 → 실패하면 반납하고 다시 획득. 로직 스레드에서만 돈다.
public sealed partial class NpcLoop
{
    /// <summary>맵 하나의 한 주기. 상태에 따라 lease 획득을 시작하거나 순찰을 돌리고 저장 시각이면 저장을 맡긴다.</summary>
    private void Tick(MapOwnership map)
    {
        switch (map.Phase)
        {
            case MapPhase.Waiting when _time.GetTimestamp() >= map.NextAttemptAt:
                Acquire(map);
                break;

            case MapPhase.Patrolling:
                foreach (var npc in map.Npcs)
                {
                    npc.Tick();
                }

                // 저장·lease 갱신 주기는 "몇 시에 했는가"라 벽시계로 잡는다. 앞 저장이 끝나지 않았으면 겹쳐 보내지 않는다.
                if (!map.Saving && _time.GetUtcNow() >= map.NextSave)
                {
                    BeginSave(map);
                }
                break;
        }
    }

    // 한 사이클은 lease 획득부터 시작한다.
    private void Acquire(MapOwnership map)
    {
        map.Phase = MapPhase.Acquiring;
        Db(token => _db.Acquire(map.MapId, _owner, token), acquired => OnAcquired(map, acquired));
    }

    private void OnAcquired(MapOwnership map, CharacterServiceResponse<NpcOwnerData> acquired)
    {
        if (acquired.Result == (int)CharacterServiceResult.Busy)
        {
            if (map.Status != NpcLoopStatus.Standby)
            {
                _log.LogInformation("NPC lease is unavailable. Map={MapId} Waiting on standby.", map.MapId);
            }

            SetStatus(map, NpcLoopStatus.Standby);
            WaitAndRetry(map, progressed: true);
            return;
        }

        if (acquired.Result != 0 || acquired.Data is null)
        {
            SetStatus(map, NpcLoopStatus.Faulted);
            _log.LogError("NPC lease acquire failed. Map={MapId} Result={Result}", map.MapId, acquired.Result);
            WaitAndRetry(map, progressed: false);
            return;
        }

        map.Held = true;
        map.Epoch = acquired.Data.OwnerEpoch;
        Db(token => _db.Load(map.MapId, _owner, map.Epoch, token), loaded => OnLoaded(map, loaded));
    }

    private void OnLoaded(MapOwnership map, CharacterServiceResponse<NpcLoadData> loaded)
    {
        if (loaded.Result != 0 || loaded.Data is null)
        {
            SetStatus(map, NpcLoopStatus.Faulted);
            _log.LogError("NPC spawn load failed. Map={MapId} Result={Result}", map.MapId, loaded.Result);
            Release(map);
            WaitAndRetry(map, progressed: false);
            return;
        }

        map.Npcs = loaded.Data.Npcs
            .Where(npc => MapCatalog.IsWalkable(npc.MapId, npc.PositionX, npc.PositionY)
                && MapCatalog.IsWalkable(npc.MapId, npc.SpawnX, npc.SpawnY)
                && MapCatalog.IsWalkable(npc.MapId, npc.PatrolX, npc.PatrolY))
            .Select(npc => new NpcState(npc)).ToList();
        map.NextSave = _time.GetUtcNow() + SaveInterval;
        map.Phase = MapPhase.Patrolling;

        PublishNpcCount();
        SetStatus(map, NpcLoopStatus.Running);
        _log.LogInformation("NPC lease acquired. Map={MapId} OwnerEpoch={OwnerEpoch} NpcCount={NpcCount}",
            map.MapId, map.Epoch, map.Npcs.Count);
    }

    /// <summary>
    /// 위치를 16마리씩 차례로 저장한 뒤 lease를 갱신한다. 저장이나 갱신에 실패하면 lease를 반납하고 다시 획득한다.
    /// 저장할 값은 지금 찍어 두고 보낸다 — 응답을 기다리는 동안 순찰이 계속되어도 보낸 값과 섞이지 않는다.
    /// </summary>
    private void BeginSave(MapOwnership map)
    {
        map.Saving = true;
        map.NextSave = _time.GetUtcNow() + SaveInterval;
        SaveChunk(map, [.. map.Npcs.Chunk(16).Select(group => group.Select(npc => npc.Save()).ToList())], 0);
    }

    private void SaveChunk(MapOwnership map, List<NpcStateData>[] chunks, int index)
    {
        if (index == chunks.Length)
        {
            Db(token => _db.Renew(map.MapId, _owner, map.Epoch, token), renewed =>
            {
                if (renewed.Result != 0)
                {
                    Fault(map, "NPC lease renew failed.", renewed.Result);
                    return;
                }

                map.Saving = false;
            });
            return;
        }

        Db(token => _db.Save(map.MapId, _owner, map.Epoch, chunks[index], token), saved =>
        {
            if (saved.Result != 0 || saved.Data is null)
            {
                Fault(map, "NPC state save failed.", saved.Result);
                return;
            }

            foreach (var state in saved.Data.Npcs)
            {
                map.Npcs.First(npc => npc.Data.NpcId == state.NpcId).Saved(state);
            }

            SaveChunk(map, chunks, index + 1);
        });
    }

    // 순찰 중 저장·갱신에 실패했다. 이미 한 번 일하던 맵이므로 대기를 늘리지 않고 곧바로 다시 획득한다.
    private void Fault(MapOwnership map, string message, int result)
    {
        SetStatus(map, NpcLoopStatus.Faulted);
        _log.LogError("{Message} Map={MapId} Result={Result}", message, map.MapId, result);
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
        Db(token => _db.Release(map.MapId, _owner, epoch, token), _ => { });
    }

    // 진행했으면 대기를 처음으로 되돌리고, 진행하지 못했으면 이번 대기 뒤 다음 대기를 늘린다(1s→2s→4s, 최대 30s).
    private void WaitAndRetry(MapOwnership map, bool progressed)
    {
        if (progressed)
        {
            map.RetryDelay = MinRetryDelay;
        }

        map.Phase = MapPhase.Waiting;
        map.NextAttemptAt = _time.GetTimestamp() + (long)(map.RetryDelay.TotalSeconds * _time.TimestampFrequency);

        if (!progressed)
        {
            map.RetryDelay = map.RetryDelay * 2 > MaxRetryDelay ? MaxRetryDelay : map.RetryDelay * 2;
        }
    }

    // 맵 하나의 상태가 바뀌면 프로세스 전체 상태를 다시 정한다.
    private void SetStatus(MapOwnership map, NpcLoopStatus status)
    {
        map.Status = status;
        Status = _maps.Any(each => each.Status == NpcLoopStatus.Running) ? NpcLoopStatus.Running
            : _maps.Any(each => each.Status == NpcLoopStatus.Standby) ? NpcLoopStatus.Standby
            : NpcLoopStatus.Faulted;
    }

    private void PublishNpcCount() => _metrics.NpcCount(_maps.Sum(map => map.Npcs.Count));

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
