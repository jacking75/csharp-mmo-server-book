using System.Diagnostics;
using System.Diagnostics.Metrics;
using SharedProtocol;

namespace FieldServer.Infrastructure;

/// <summary>
/// Field 서버의 게임 지표. 로직 스레드가 틱과 일감마다 호출하므로 계측이 측정 대상을 왜곡하지 않도록 할당을 만들지 않는다.
/// 태그는 값 타입인 <see cref="TagList"/>로 넘기고 태그 문자열은 호출자가 상수로 갖는다.
/// </summary>
public sealed class FieldMetrics
{
    public const string MeterName = "MMORPG.Field";

    // 50ms 틱을 재는 히스토그램이라 기본 버킷(ms 기준 0~1000)이 전혀 맞지 않는다. 경계를 직접 준다.
    // 0.5ms부터 500ms까지 — 정상 틱(수 ms)과 완전히 밀린 틱(수백 ms)이 같은 그래프에서 보여야 한다.
    private static readonly InstrumentAdvice<double> TickSecondsAdvice = new()
    {
        HistogramBucketBoundaries = [0.0005, 0.001, 0.002, 0.005, 0.01, 0.02, 0.05, 0.1, 0.25, 0.5],
    };

    private static readonly InstrumentAdvice<int> CommandCountAdvice = new()
    {
        HistogramBucketBoundaries = [0, 1, 2, 5, 10, 25, 50, 100, 250, 500],
    };

    /// <summary>기동 때 DBWorker에서 읽는 표. 하나라도 0이면 이 Field는 잘못된 값으로 게임을 제공할 수 있다.</summary>
    public static readonly string[] CatalogNames = ["skill", "combat", "npc spawn"];

    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, int> _catalogLoaded =
        new(CatalogNames.ToDictionary(name => name, _ => 0));
    private readonly Counter<long> _catalogLoadFailed;
    private readonly Meter _meter = new(MeterName);
    private readonly Histogram<double> _tickDuration;
    private readonly Histogram<double> _tickDelay;
    private readonly Histogram<int> _tickCommands;
    private readonly Counter<long> _snapshotSent;
    private readonly Counter<long> _queueDropped;
    private readonly Counter<long> _queueRejected;
    private readonly Counter<long> _dbQueueRejected;
    private readonly Counter<long> _saveFailed;
    private readonly Counter<long> _leaveSaveFailed;
    private readonly Counter<long> _commandFailed;
    private readonly Counter<long> _tickFailed;
    private readonly Counter<long> _rewardRetried;
    private readonly Counter<long> _rewardLost;
    private readonly Counter<long> _economyRolledBack;
    private readonly Counter<long> _aoiCycleSkipped;
    private readonly Counter<long> _packetOversized;
    private readonly Counter<long> _anomalyDetected;

    private int _characters;
    private Func<IEnumerable<Measurement<int>>>? _dbQueueDepths;

    public FieldMetrics()
    {
        _tickDuration = _meter.CreateHistogram<double>("field.tick.duration", "s",
            "한 틱이 실제로 일한 시간(월드 갱신·시야·저장 시작). 패킷·DB 결과는 틱을 기다리지 않고 틱 사이에 처리된다.",
            advice: TickSecondsAdvice);
        _tickDelay = _meter.CreateHistogram<double>("field.tick.delay", "s",
            "틱이 예정보다 늦게 시작한 정도. 플레이어가 체감하는 밀림이다.", advice: TickSecondsAdvice);
        _tickCommands = _meter.CreateHistogram<int>("field.tick.commands", "{command}",
            "직전 틱 이후 로직 스레드가 처리한 일감(패킷·DB 결과·내부 요청) 수.", advice: CommandCountAdvice);
        _snapshotSent = _meter.CreateCounter<long>("field.snapshot.sent", "By",
            "Gateway로 내보낸 월드 스냅샷 바이트. 초당 대역폭은 rate()로 본다.");
        _queueDropped = _meter.CreateCounter<long>("field.queue.dropped", "{item}",
            "주인 Gateway가 가져가지 않아 수명이 지나 버린 큐 항목 수.");
        _queueRejected = _meter.CreateCounter<long>("field.queue.rejected", "{item}",
            "큐 상한을 넘겨 거절한 항목 수.");
        _dbQueueRejected = _meter.CreateCounter<long>("field.db.queue.rejected", "{lane}",
            "DBWorker 요청 큐가 가득 차 거절한 요청 수.");
        _saveFailed = _meter.CreateCounter<long>("field.save.failed", "{request}",
            "runtime 저장 실패 수. result 라벨로 DBWorker 응답 원인을 나눈다.");
        _leaveSaveFailed = _meter.CreateCounter<long>("field.leave.save_failed", "{character}",
            "퇴장 마지막 저장 실패 수. lease는 이 실패와 관계없이 반납한다.");
        _commandFailed = _meter.CreateCounter<long>("field.command.failed", "{command}",
            "로직 스레드 일감 예외 수. 하나의 실패가 루프 전체를 멈추면 안 된다.");
        _tickFailed = _meter.CreateCounter<long>("field.tick.failed", "{tick}",
            "로직 스레드 루프 본문(틱·일감 꺼내기)이 예외로 끝난 횟수. 스레드는 죽지 않고 계속 돈다. 0이 아니면 사람이 로그를 본다.");
        _rewardRetried = _meter.CreateCounter<long>("field.reward.retried", "{attempt}",
            "결과를 모르는 경제 요청(처치 보상·장비·버리기·상점·우편·퀘스트)을 같은 번호로 다시 보낸 횟수. 오르는 동안은 DBWorker가 요청을 받지 못하고 있다.");
        _rewardLost = _meter.CreateCounter<long>("field.reward.lost", "{reward}",
            "끝내 DB에 넣지 못한 처치 보상 수. 0이 아니면 오류 로그의 요청 내용으로 운영자가 보상해야 한다.");
        _economyRolledBack = _meter.CreateCounter<long>("field.economy.rolled_back", "{change}",
            "메모리에 먼저 반영했다가 DB가 거절해 되돌린 변경 수(kind=KillReward·Equipment·Discard·Shop). Field의 판정과 DB가 어긋났다는 뜻이라 0에 가까워야 한다.");
        _aoiCycleSkipped = _meter.CreateCounter<long>("field.aoi.cycle.skipped", "{cycle}",
            "보내지 못한 패킷이 밀려 시야 갱신을 건너뛴 주기 수. 느린 세션이 몇 번이나 뒤처졌는가다.");
        _packetOversized = _meter.CreateCounter<long>("field.packet.oversized", "{packet}",
            "프레임 상한을 넘겨 버린 패킷 수. 0이 아니면 나눠 보내는 규칙에 구멍이 있다는 뜻이다.");
        _anomalyDetected = _meter.CreateCounter<long>("field.anomaly.detected", "{signal}",
            "사람답지 않은 조작 흔적을 관찰한 횟수. kind 라벨로 종류를 나눈다. 제재 근거가 아니라 관찰값이다.");

        _catalogLoadFailed = _meter.CreateCounter<long>("field.catalog.load.failed", "{attempt}",
            "기동 때 읽는 표(catalog 라벨)의 적재 실패 횟수. 성공할 때까지 계속 재시도하므로 오르는 동안은 Field가 준비되지 않은 상태다.");
        _meter.CreateObservableGauge("field.catalog.loaded", CatalogStates, "{catalog}",
            "표 적재 여부(1 적재됨, 0 아직). 0이 하나라도 있으면 readiness가 내려가 있다.");
        _meter.CreateObservableGauge("field.characters", () => Volatile.Read(ref _characters), "{character}",
            "이 Field에 접속해 있는 캐릭터 수.");
    }

    /// <summary>
    /// 한 틱에서 "실제로 일한 시간"과 "예정보다 늦게 시작한 정도"를 나눠 잰다.
    /// duration이 짧은데 delay만 크면 원인은 틱 바깥(틱 사이 일감 처리가 길어짐·GC 일시정지)이고,
    /// 둘이 함께 커지면 로직 스레드가 들어오는 일을 감당하지 못하는 것이다. 원인이 다르면 대응도 다르므로 따로 잰다.
    /// </summary>
    public void RecordTick(TimeSpan duration, TimeSpan delay, int commands)
    {
        _tickDuration.Record(duration.TotalSeconds);
        _tickDelay.Record(delay.TotalSeconds);
        _tickCommands.Record(commands);
    }

    /// <summary>접속자 수는 권위 루프가 밀어 넣는다. 다른 스레드가 월드(딕셔너리)를 들여다보지 않게 하기 위해서다.</summary>
    public void RecordCharacters(int characters) => Volatile.Write(ref _characters, characters);

    /// <summary>
    /// 큐 깊이와 마지막 틱의 나이를 <b>읽는 순간</b> 계산하는 계기로 등록한다. 큐는 스레드 안전한 <c>ConcurrentQueue</c>라
    /// 어느 스레드에서 세어도 된다. 예전에는 루프가 틱마다 값을 밀어 넣어서, 루프가 멈추면 큐가 8,192건 쌓여도 0으로 보였다.
    /// 틱 나이(<c>field.tick.age</c>)는 정지 자체를 직접 보이는 짝 지표다 — 루프가 멈추면 이 값만 계속 오른다.
    /// </summary>
    public void ObserveLoop(Func<int> commands, Func<int> publicPackets, Func<int> transferRequests, Func<TimeSpan?> sinceLastTick)
    {
        _meter.CreateObservableGauge("field.queue.depth", () => new[]
        {
            new Measurement<int>(commands(), new TagList { { "queue", "command" } }),
            new Measurement<int>(publicPackets(), new TagList { { "queue", "public packet" } }),
            new Measurement<int>(transferRequests(), new TagList { { "queue", "transfer request" } }),
        }, "{item}", "큐에 쌓여 있는 항목 수. 읽는 순간의 값이라 로직 스레드가 멈춰도 낡지 않는다.");
        _meter.CreateObservableGauge("field.tick.age", () => sinceLastTick()?.TotalSeconds ?? 0, "s",
            "마지막 틱이 시작된 뒤로 지난 시간. 정상이면 틱 주기(0.05) 안팎이고, 루프가 멈추면 계속 오른다.");
    }

    public void SnapshotSent(int bytes) => _snapshotSent.Add(bytes);

    public void AoiCycleSkipped() => _aoiCycleSkipped.Add(1);

    public void PacketOversized() => _packetOversized.Add(1);

    public void AnomalyDetected(string kind) => _anomalyDetected.Add(1, new TagList { { "kind", kind } });

    public void QueueDropped(string queue, int count) => _queueDropped.Add(count, new TagList { { "queue", queue } });

    public void QueueRejected(string queue) => _queueRejected.Add(1, new TagList { { "queue", queue } });

    public void DbQueueRejected(DbLane lane) => _dbQueueRejected.Add(1, new TagList { { "lane", lane.ToString() } });

    public void SaveFailed(int result) => _saveFailed.Add(1, new TagList { { "result", ((CharacterServiceResult)result).ToString() } });

    public void LeaveSaveFailed() => _leaveSaveFailed.Add(1);

    public void CommandFailed() => _commandFailed.Add(1);

    public void TickFailed() => _tickFailed.Add(1);

    public void RewardRetried() => _rewardRetried.Add(1);

    public void RewardLost() => _rewardLost.Add(1);

    public void EconomyRolledBack(string kind) => _economyRolledBack.Add(1, new TagList { { "kind", kind } });

    public void CatalogLoaded(string catalog) => _catalogLoaded[catalog] = 1;

    public void CatalogLoadFailed(string catalog) => _catalogLoadFailed.Add(1, new TagList { { "catalog", catalog } });

    private IEnumerable<Measurement<int>> CatalogStates()
        => _catalogLoaded.Select(state => new Measurement<int>(state.Value, new TagList { { "catalog", state.Key } }));

    public void SetDbQueueDepthProvider(Func<IEnumerable<Measurement<int>>> provider)
    {
        if (_dbQueueDepths is not null)
        {
            return;
        }

        _dbQueueDepths = provider;
        _meter.CreateObservableGauge("field.db.queue.depth", DbQueueDepths, "{lane}",
            "DBWorker 요청 레인별 대기 항목 수.");
    }

    public IEnumerable<Measurement<int>> DbQueueDepths() => _dbQueueDepths?.Invoke() ?? [];
}
