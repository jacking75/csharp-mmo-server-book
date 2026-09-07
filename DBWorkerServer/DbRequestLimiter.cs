namespace DBWorkerServer;

public sealed class DbRequestLimiter(int capacity)
{
    private readonly SemaphoreSlim _slots = new(capacity, capacity);

    public bool TryEnter(out IDisposable lease)
    {
        if (!_slots.Wait(0))
        {
            lease = EmptyLease.Instance;
            return false;
        }

        lease = new Lease(_slots);
        return true;
    }

    private sealed class Lease(SemaphoreSlim slots) : IDisposable
    {
        private SemaphoreSlim? _slots = slots;

        public void Dispose() => Interlocked.Exchange(ref _slots, null)?.Release();
    }

    private sealed class EmptyLease : IDisposable
    {
        public static readonly EmptyLease Instance = new();
        public void Dispose() { }
    }
}
