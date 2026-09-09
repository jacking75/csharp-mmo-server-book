using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace NPCServer.Simulation;

// NPC 서버의 게임 지표. 100ms 순찰 루프 안에서 호출되므로 할당을 만들지 않는다.
public sealed class NpcMetrics
{
    public const string MeterName = "MMORPG.NPC";

    // 100ms 루프라 기본 버킷(ms 기준 0~1000)이 맞지 않는다. Field와 같은 눈금을 쓴다.
    private static readonly InstrumentAdvice<double> LoopSecondsAdvice = new()
    {
        HistogramBucketBoundaries = [0.0005, 0.001, 0.002, 0.005, 0.01, 0.02, 0.05, 0.1, 0.25, 0.5],
    };

    // 상태 라벨은 루프에서 매번 만들지 않도록 미리 만들어 둔다.
    private static readonly NpcLoopStatus[] Statuses = Enum.GetValues<NpcLoopStatus>();
    private static readonly string[] StatusNames = Statuses.Select(status => status.ToString()).ToArray();

    private readonly Meter _meter = new(MeterName);
    private readonly Histogram<double> _loopDelay;
    private readonly Counter<long> _snapshotSends;

    private int _npcCount;
    private int _status = (int)NpcLoopStatus.Starting;

    public NpcMetrics()
    {
        _loopDelay = _meter.CreateHistogram<double>("npc.loop.delay", "s",
            "순찰 루프가 예정보다 늦게 시작한 정도.", advice: LoopSecondsAdvice);
        _snapshotSends = _meter.CreateCounter<long>("npc.snapshot.sends", "{send}",
            "Field로 보낸 스냅샷 수. 전송 실패율은 result 라벨로 나눠 본다.");

        _meter.CreateObservableGauge("npc.count", () => Volatile.Read(ref _npcCount), "{npc}",
            "이 서버가 지금 돌리고 있는 NPC 수.");
        _meter.CreateObservableGauge("npc.lease.status", LeaseStates, "{state}",
            "월드 owner lease 상태(1=현재 상태). Standby는 다른 인스턴스가 lease를 쥐고 있다는 뜻이다.");
    }

    public void LoopDelay(TimeSpan delay) => _loopDelay.Record(delay.TotalSeconds);

    public void SnapshotSent(string result) => _snapshotSends.Add(1, new TagList { { "result", result } });

    public void NpcCount(int count) => Volatile.Write(ref _npcCount, count);

    public void LeaseStatus(NpcLoopStatus status) => Volatile.Write(ref _status, (int)status);

    private IEnumerable<Measurement<int>> LeaseStates()
    {
        var current = Volatile.Read(ref _status);
        for (var i = 0; i < Statuses.Length; i++)
            yield return new Measurement<int>((int)Statuses[i] == current ? 1 : 0, new TagList { { "status", StatusNames[i] } });
    }
}
