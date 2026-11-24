namespace FieldServer.World;

/// <summary>
/// 사람이 조작한 것으로 보기 어려운 흔적을 세어 둔다.
///
/// **자동 제재를 하지 않는다.** 지표와 로그만 남긴다. 탐지 규칙은 실제 플레이 자료를 보기 전에는
/// 반드시 틀리고, 틀린 규칙으로 계정을 막는 것이 봇을 놓치는 것보다 훨씬 비싸기 때문이다.
/// 여기서 나오는 수치는 게임 로그가 쌓이면 임계값을 다시 정하기 위한 출발점이다.
///
/// 보는 것은 셋이다.
///   * 입력 간격의 편차 — 사람은 50ms와 87ms를 섞어 누르고 매크로는 늘 같은 간격으로 누른다.
///   * 시간당 처치 수 — 자동 사냥은 사람이 유지할 수 없는 속도를 몇 시간이고 이어 간다.
///   * 거절당한 공격 — 정상 클라이언트는 사거리 밖이나 쿨다운 중에 공격을 보내지 않는다.
///     자기 화면 없이 좌표만 보고 쏘는 쪽은 이 값이 크다.
///
/// Field 로직 스레드에서만 만진다.
/// </summary>
public sealed class AnomalyWatch(TimeProvider time)
{
    /// <summary>편차를 재려면 표본이 어느 정도 쌓여야 한다. 몇 번 눌렀다고 판단하지 않는다.</summary>
    private const int IntervalSamples = 64;

    /// <summary>이보다 고른 간격은 손가락으로 만들기 어렵다.</summary>
    private const double SuspiciousIntervalStdDevMs = 2d;

    /// <summary>사람이 이어 가기 어려운 처치 속도(시간당). 실측 자료가 쌓이면 다시 정한다.</summary>
    private const int SuspiciousKillsPerHour = 600;

    /// <summary>1분 안에 이만큼 거절당하면 화면을 보고 있지 않다는 뜻이다.</summary>
    private const int SuspiciousRejectedAttacksPerMinute = 60;

    private static readonly TimeSpan KillWindow = TimeSpan.FromHours(1);
    private static readonly TimeSpan RejectionWindow = TimeSpan.FromMinutes(1);

    private readonly TimeProvider _time = time;
    private readonly double[] _intervals = new double[IntervalSamples];
    private readonly Queue<long> _kills = new();
    private readonly HashSet<string> _raised = [];
    private readonly Queue<string> _pending = new();
    private int _intervalCount;
    private long _lastInputTimestamp;
    private long _rejectionWindowStart;
    private int _rejectedAttacks;

    public void RecordInput(long timestamp)
    {
        if (_lastInputTimestamp != 0)
        {
            _intervals[_intervalCount % IntervalSamples] = _time.GetElapsedTime(_lastInputTimestamp, timestamp).TotalMilliseconds;
            _intervalCount++;
            if (_intervalCount >= IntervalSamples && _intervalCount % IntervalSamples == 0 && StdDev() < SuspiciousIntervalStdDevMs)
            {
                Raise("input-cadence");
            }
        }

        _lastInputTimestamp = timestamp;
    }

    public void RecordKill(long timestamp)
    {
        _kills.Enqueue(timestamp);
        while (_kills.Count > 0 && _time.GetElapsedTime(_kills.Peek(), timestamp) > KillWindow)
        {
            _kills.Dequeue();
        }

        if (_kills.Count > SuspiciousKillsPerHour)
        {
            Raise("kill-rate");
        }
    }

    public void RecordRejectedAttack(long timestamp)
    {
        if (_rejectionWindowStart == 0 || _time.GetElapsedTime(_rejectionWindowStart, timestamp) > RejectionWindow)
        {
            _rejectionWindowStart = timestamp;
            _rejectedAttacks = 0;
        }

        if (++_rejectedAttacks > SuspiciousRejectedAttacksPerMinute)
        {
            Raise("invalid-attack");
        }
    }

    /// <summary>새로 올라온 신호를 하나 가져간다. 같은 신호는 세션당 한 번만 알린다.</summary>
    public bool TryTakeRaised(out string kind)
    {
        if (_pending.Count > 0)
        {
            kind = _pending.Dequeue();
            return true;
        }

        kind = string.Empty;
        return false;
    }

    private void Raise(string kind)
    {
        if (_raised.Add(kind))
        {
            _pending.Enqueue(kind);
        }
    }

    private double StdDev()
    {
        var mean = _intervals.Average();
        return Math.Sqrt(_intervals.Sum(value => (value - mean) * (value - mean)) / IntervalSamples);
    }
}
