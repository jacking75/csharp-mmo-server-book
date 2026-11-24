using System.Collections.Concurrent;

namespace FieldServer.Infrastructure;

/// <summary>
/// 로직 스레드가 처리할 일감 줄. 클라이언트 패킷, DB 스레드가 돌려준 결과, 내부 HTTP 요청이 모두 여기로 들어오고
/// 꺼내는 쪽은 로직 스레드 하나뿐이다. 그래서 월드 상태에는 잠금이 없다.
///
/// 넣는 쪽은 넣은 뒤 신호를 켠다. 로직 스레드는 할 일이 없을 때만 이 신호를 기다리므로
/// 일감이 들어오는 즉시 깨어나 처리한다 — 다음 틱까지 기다리지 않는다.
/// </summary>
public sealed class LogicQueue : IDisposable
{
    /// <summary>바깥에서 들어오는 일감(패킷·HTTP 요청)의 상한. 이보다 쌓였다면 로직 스레드가 이미 감당하지 못하는 상태다.</summary>
    public const int MaxPendingExternal = 8192;

    private readonly ConcurrentQueue<Action> _items = new();
    private readonly AutoResetEvent _arrived = new(false);

    public int Count => _items.Count;

    /// <summary>상한 없이 넣는다. DB 결과처럼 이미 시작한 일을 마무리하는 일감은 버리면 그 일이 영영 끝나지 않는다.</summary>
    public void Post(Action work)
    {
        _items.Enqueue(work);
        _arrived.Set();
    }

    /// <summary>바깥 일감을 넣는다. 상한을 넘었으면 넣지 않고 false다.</summary>
    public bool TryPost(Action work)
    {
        if (_items.Count >= MaxPendingExternal)
        {
            return false;
        }

        Post(work);
        return true;
    }

    public bool TryTake(out Action work) => _items.TryDequeue(out work!);

    /// <summary>일감이 들어오거나 시간이 다 될 때까지 기다린다. 로직 스레드만 부른다.</summary>
    public void WaitForWork(TimeSpan timeout) => _arrived.WaitOne(timeout);

    public void Dispose() => _arrived.Dispose();
}
