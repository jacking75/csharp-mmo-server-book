using System.Collections.Concurrent;

namespace SharedObservability;

/// <summary>
/// 같은 종류의 로그가 폭주하지 않게 키마다 "구간당 한 번"만 통과시킨다.
/// DB가 죽으면 요청마다 같은 예외(스택 12줄)가 쌓이고, 큐가 가득 차면 거절마다 경고가 한 줄씩 쌓여서
/// 로그가 장애를 키운다. 막힌 횟수는 지표가 이미 세므로(예: <c>dbworker_database_errors_total</c>) 로그에는 대표 한 줄만 남기고,
/// 그 줄에 "그동안 가린 수"를 실어 규모를 알린다.
/// </summary>
public sealed class LogThrottle(TimeSpan interval, TimeProvider? time = null)
{
    /// <summary>서버 전체가 함께 쓰는 기본 제한기. 구간은 10초다.</summary>
    public static LogThrottle Shared { get; } = new(TimeSpan.FromSeconds(10));

    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly ConcurrentDictionary<string, Entry> _entries = new();

    /// <summary>이 키의 로그를 지금 남겨도 되면 true. <paramref name="suppressed"/>는 지난번 이후 가린 횟수다.</summary>
    public bool TryPass(string key, out int suppressed)
    {
        var now = _time.GetTimestamp();
        var entry = _entries.GetOrAdd(key, _ => new Entry());
        lock (entry)
        {
            if (entry.LastPassed != 0 && _time.GetElapsedTime(entry.LastPassed, now) < interval)
            {
                entry.Suppressed++;
                suppressed = 0;
                return false;
            }

            suppressed = entry.Suppressed;
            entry.Suppressed = 0;
            entry.LastPassed = now;
            return true;
        }
    }

    private sealed class Entry
    {
        public long LastPassed;
        public int Suppressed;
    }
}
