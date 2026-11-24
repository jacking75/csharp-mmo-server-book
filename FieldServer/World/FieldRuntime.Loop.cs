using FieldServer.Infrastructure;
using SharedObservability;
using SharedProtocol;
using SharedWorld;
using System.Diagnostics;

namespace FieldServer.World;

// ---- 로직 스레드 ------------------------------------------------------------------
public sealed partial class FieldRuntime
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        _thread = new Thread(RunLoop) { IsBackground = true, Name = "field-logic" };
        _thread.Start();
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        _stopping.Cancel();
        // 다음 틱까지 기다리는 중이면 곧바로 깨워 멈추게 한다.
        _logic.Post(() => { });
        _thread?.Join();
        return Task.CompletedTask;
    }

    public void Dispose() => _stopping.Dispose();

    /// <summary>
    /// 로직 스레드의 본체.
    ///   1. 큐에 들어온 일감(패킷·DB 결과·내부 요청)을 바로 처리한다.
    ///   2. 틱 시각이 됐으면 틱을 돈다.
    ///   3. 할 일이 없으면 다음 틱까지 남은 시간만큼 기다린다. 그 사이 일감이 들어오면 즉시 깨어난다.
    /// </summary>
    private void RunLoop()
    {
        LoadCatalogs();

        // 큐 깊이와 틱 나이는 지표를 읽는 순간 계산한다. 루프가 멈춰도 값이 낡지 않는다.
        _metrics.ObserveLoop(() => _logic.Count, () => _publicPackets.Count, () => _transferRequests.Count, () => SinceLastTick);

        var tickPeriod = (long)(TickPeriod.TotalSeconds * _time.TimestampFrequency);
        var nextTickAt = _time.GetTimestamp();
        while (!_stopping.IsCancellationRequested)
        {
            // 예외 한 번이 이 스레드를 죽이면 종료 경로(DrainAsync)가 기댈 곳이 없어 저장·lease 반납 없이 시한에 걸린다.
            // 일감 예외(RunCommand)와 같은 정책으로, 로그와 지표를 남기고 계속 돈다.
            try
            {
                ProcessCommands();

                var now = _time.GetTimestamp();
                if (now >= nextTickAt)
                {
                    RunTick(now);

                    // 밀렸으면 몰아서 따라잡지 않고 지금부터 한 주기 뒤로 잡는다.
                    nextTickAt += tickPeriod;
                    if (nextTickAt <= now)
                    {
                        nextTickAt = now + tickPeriod;
                    }
                }

                SignalOutbound();
            }
            catch (Exception exception)
            {
                _metrics.TickFailed();
                _logger.LogError(exception, "Field logic loop failed. The loop continues.");
            }

            var untilNextTick = _time.GetElapsedTime(_time.GetTimestamp(), nextTickAt);
            if (untilNextTick > TimeSpan.Zero)
            {
                _logic.WaitForWork(untilNextTick);
            }
        }
    }

    /// <summary>
    /// 지금 큐에 있는 만큼만 처리한다. 일감이 끊임없이 들어와도 틱이 밀리지 않도록, 처리하는 동안 새로 들어온 것은 다음 바퀴에서 본다.
    /// </summary>
    private void ProcessCommands()
    {
        for (var remaining = _logic.Count; remaining > 0 && _logic.TryTake(out var command); remaining--)
        {
            RunCommand(command);
            _commandsSinceTick++;
        }
    }

    /// <summary>
    /// 게임 세계의 한 번의 전진(이동·NPC·시야·주기 저장·예약된 일). 루프와 분리해 두면 테스트가 시간을 직접 움직이며
    /// DB 결과가 돌아온 뒤의 다음 틱을 재현할 수 있다. 큐에 남은 일감을 먼저 처리한다.
    /// </summary>
    internal void RunTick(long tickStart)
    {
        ProcessCommands();

        // 밀린 정도는 "직전 틱 시작부터 이번 틱 시작까지 - 주기"로 잰다.
        var delay = _previousTickStart == 0 ? TimeSpan.Zero : _time.GetElapsedTime(_previousTickStart, tickStart) - TickPeriod;
        _previousTickStart = tickStart;
        // 헬스체크가 로직 스레드 밖에서 읽는다. 루프가 멈추면 이 값이 늙는 것이 곧 장애 신호다.
        Interlocked.Exchange(ref _lastTickAt, tickStart);
        _metrics.RecordCharacters(_world.Players.Count);

        _world.Tick(_time.GetTimestamp());
        StartPortalTransfers(tickStart);
        Interlocked.Increment(ref _tick);

        // 시야 계산과 직렬화를 로직 스레드 안에서 한다. 월드 상태를 만지는 유일한 스레드라 잠금이 없고,
        // Gateway 링크는 만들어진 바이트를 큐에서 가져가기만 하면 된다.
        if (_tick % _options.AoiIntervalTicks == 0)
        {
            PublishVision();
        }

        ReportAnomalies();
        SaveDuePlayers(tickStart);
        RunNextTickWork();
        RunScheduled(tickStart);
        CleanExpiredIfDue(tickStart);

        // 음수 delay(조금 일찍 돈 경우)는 밀린 것이 아니므로 0으로 본다.
        _metrics.RecordTick(_time.GetElapsedTime(tickStart), delay > TimeSpan.Zero ? delay : TimeSpan.Zero, _commandsSinceTick);
        _commandsSinceTick = 0;
    }

    private void SaveDuePlayers(long tickStart)
    {
        _dueSaves.Clear();
        _world.CollectDueSaves(tickStart, _dueSaves);
        foreach (var (player, save) in _dueSaves)
        {
            Persist(player, save, DbLane.Save);
        }
    }

    private void CleanExpiredIfDue(long tickStart)
    {
        var cleanupInterval = (long)(_options.CleanupIntervalSeconds * _time.TimestampFrequency);
        if (_nextCleanupAt == 0)
        {
            _nextCleanupAt = tickStart + cleanupInterval;
        }
        else if (tickStart >= _nextCleanupAt)
        {
            CleanExpired();
            _nextCleanupAt = tickStart + cleanupInterval;
        }
    }

    // 루프 경계의 예외 격리를 단위 테스트로 확인할 때도 실제 큐를 사용한다.
    internal void EnqueueLoopCommand(Action command) => _logic.Post(command);

    /// <summary>바깥에서 들어온 일감을 큐에 넣는다. 상한을 넘었으면 버리고 거절을 센다.</summary>
    private bool TryPost(Action command)
    {
        if (_logic.TryPost(command))
        {
            return true;
        }

        ReportRejected("command");
        return false;
    }

    /// <summary>다음 틱에 다시 볼 일을 맡긴다. 시각이 아니라 틱 수로 세므로 진행 중인 저장을 기다리는 데 쓴다.</summary>
    private void OnNextTick(Action work) => _nextTick.Add(work);

    private void RunNextTickWork()
    {
        if (_nextTick.Count == 0)
        {
            return;
        }

        // 일감이 자기를 다시 맡기면 새 목록에 들어가 다음 틱에 돈다. 같은 틱 안에서 끝없이 돌지 않는다.
        var due = _nextTick;
        _nextTick = [];
        foreach (var work in due)
        {
            RunCommand(work);
        }
    }

    /// <summary><paramref name="delay"/> 뒤의 첫 틱에 할 일을 맡긴다(재시도 간격). 틱마다 시각을 보므로 오차는 한 틱 이내다.</summary>
    private void Schedule(TimeSpan delay, Action work)
        => _scheduled.Enqueue(work, _time.GetTimestamp() + (long)(delay.TotalSeconds * _time.TimestampFrequency));

    private void RunScheduled(long now)
    {
        while (_scheduled.TryPeek(out _, out var dueAt) && dueAt <= now)
        {
            RunCommand(_scheduled.Dequeue());
        }
    }

    private void RunCommand(Action command)
    {
        try
        {
            command();
        }
        catch (Exception exception)
        {
            _metrics.CommandFailed();
            _logger.LogError(exception, "Field command failed.");
        }
    }

    /// <summary>
    /// 로직 스레드 밖(내부 HTTP 요청·종료 처리·Gateway 링크)에서 로직 스레드에 일을 맡기고 결과를 기다리는 입구다.
    /// <paramref name="start"/>는 로직 스레드에서 돌고, 일이 끝나면(DB 왕복을 거친 뒤일 수도 있다) 받은 함수로 결과를 넘긴다.
    /// 기다리는 것은 부른 쪽(HTTP 스레드)이고 로직 스레드는 기다리지 않는다. 큐가 가득 찼으면 맡기지 않고 실패로 돌려준다.
    /// </summary>
    private Task<T> OnLoopAsync<T>(Action<Action<T>> start, CancellationToken token)
    {
        var completion = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);

        // 부른 쪽의 추적 문맥을 로직 스레드로 넘긴다. 거기서 DB 스레드에 맡기는 요청이 이 문맥을 이어받아
        // 입장 요청이 Gateway부터 DBWorker까지 한 트레이스로 이어진다.
        var caller = Activity.Current;
        var posted = TryPost(() =>
        {
            var previous = Activity.Current;
            Activity.Current = caller;
            try
            {
                start(result => completion.TrySetResult(result));
            }
            catch (Exception exception)
            {
                completion.TrySetException(exception);
            }
            finally
            {
                Activity.Current = previous;
            }
        });

        if (!posted)
        {
            completion.SetException(new InvalidOperationException("Field logic queue is full."));
        }

        return completion.Task.WaitAsync(token);
    }

    /// <summary>로직 스레드에서 한 번에 끝나는 일을 맡기고 결과를 기다린다.</summary>
    private Task<T> OnLoopAsync<T>(Func<T> operation, CancellationToken token) => OnLoopAsync<T>(done => done(operation()), token);

    /// <summary>
    /// 이번 주기에 각 세션이 알아야 할 것을 만든다. 로직 스레드에서만 부른다.
    /// </summary>
    private void PublishVision()
    {
        var cycle = ++_aoiCycle;
        var tick = Interlocked.Read(ref _tick);
        var timestamp = _time.GetTimestamp();

        foreach (var player in _world.Players)
        {
            if (_pendingBySession.GetValueOrDefault(player.Admission.AdmissionId) >= _options.MaxPendingAoiPacketsPerSession)
            {
                // 밀린 세션은 이번 주기를 통째로 건너뛴다. 시야 기억을 갱신하지 않았으므로 다음 주기가
                // 그동안의 차이를 한 번에 담는다 — 오래된 위치 delta가 최신 하나로 합쳐지는 자리가 여기다.
                player.Vision.SkippedCycles++;
                _metrics.AoiCycleSkipped();
                continue;
            }

            player.Vision.SkippedCycles = 0;
            _aoi.Publish(player, cycle, tick, timestamp, this);
        }
    }

    /// <summary>
    /// 사람답지 않은 흔적을 로그와 지표로만 남긴다. 여기서 계정을 막지 않는다 —
    /// 임계값이 실제 자료로 검증되기 전에는 정상 플레이를 잘못 잡을 가능성이 더 크다.
    /// </summary>
    private void ReportAnomalies()
    {
        foreach (var player in _world.Players)
        {
            while (player.Anomalies.TryTakeRaised(out var kind))
            {
                _metrics.AnomalyDetected(kind);
                _logger.LogWarning("Anomaly observed. Kind={Kind} Character={CharacterId} Account={AccountId}",
                    kind, player.Admission.CharacterId, player.Admission.AccountId);

                // 사람이 볼 수 있는 검토 목록에도 올린다. 로직 스레드는 결과를 기다리지 않는다.
                ReportAnomalyToReviewQueue(player.Admission.WorldId, player.Admission.AccountId, player.Admission.CharacterId, kind);
            }
        }
    }

    /// <summary>
    /// 관찰 기록을 운영이 볼 수 있는 곳에 남긴다.
    ///
    /// 로직 스레드에서 부르므로 <b>기다리지 않는다</b> — 보고는 스레드 풀에서 보내고 결과를 돌려받지 않는다.
    /// 캐릭터 상태를 바꾸지 않으므로 순서를 지키는 DB 스레드 줄에 세울 이유도 없다.
    /// 실패해도 게임에는 아무 영향이 없어야 하고, 그 대신 조용히 사라지지 않도록 실패를 로그로 남긴다.
    /// </summary>
    private void ReportAnomalyToReviewQueue(int worldId, long accountId, long characterId, string kind)
        => Task.Run(() =>
        {
            var request = new AnomalyReportRequest { WorldId = worldId, AccountId = accountId, CharacterId = characterId, Kind = kind };
            if (!_dbWorker.ReportAnomaly(request))
            {
                _logger.LogWarning("Anomaly report was not stored. Character={CharacterId} Kind={Kind}", characterId, kind);
            }
        }).Observe(_logger, "anomaly report");
}
