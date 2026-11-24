namespace SharedPersistence;

public static class DatabaseWriteGate
{
    private static readonly SemaphoreSlim SqliteGate = new(1, 1);

    public static async Task<IDisposable> EnterAsync(DatabaseProvider provider, CancellationToken cancellationToken = default)
    {
        if (provider != DatabaseProvider.Sqlite)
        {
            return EmptyLease.Instance;
        }

        await SqliteGate.WaitAsync(cancellationToken);
        return new SqliteLease();
    }

    private sealed class SqliteLease : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            SqliteGate.Release();
        }
    }

    private sealed class EmptyLease : IDisposable
    {
        public static readonly EmptyLease Instance = new();

        public void Dispose()
        {
        }
    }
}
