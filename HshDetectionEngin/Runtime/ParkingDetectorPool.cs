namespace HshDetectionEngin;

// Models are serial within a session, while independent sessions may use up to
// two single-thread inference slots. Retirement never disposes a model in use.
internal sealed class ParkingDetectorPool<T>(int capacity) : IDisposable where T : IDisposable
{
    private sealed class Entry(T value)
    {
        public readonly T Value = value;
        public readonly SemaphoreSlim Serial = new(1, 1);
        public int Users;
        public bool Retired;
    }

    private readonly object _gate = new();
    private readonly Dictionary<(string Model, int InputSize), Entry> _entries = [];
    private readonly SemaphoreSlim _slots = new(Math.Clamp(capacity, 1, 2), Math.Clamp(capacity, 1, 2));
    private bool _disposed;
    public int Count { get { lock (_gate) return _entries.Count; } }

    public async Task<TResult> RunAsync<TResult>(
        (string Model, int InputSize) key,
        Func<T> create,
        IReadOnlySet<(string Model, int InputSize)> retained,
        Func<T, TResult> run,
        CancellationToken token)
    {
        Entry entry;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            token.ThrowIfCancellationRequested();
            if (!_entries.TryGetValue(key, out entry!))
            {
                Prune(retained);
                _entries.Add(key, entry = new(create()));
            }
            entry.Users++;
        }
        try
        {
            // Do not occupy a global slot while waiting on the same model.
            await entry.Serial.WaitAsync(token).ConfigureAwait(false);
            try
            {
                await _slots.WaitAsync(token).ConfigureAwait(false);
                try
                {
                    token.ThrowIfCancellationRequested();
                    return run(entry.Value);
                }
                finally { _slots.Release(); }
            }
            finally { entry.Serial.Release(); }
        }
        finally
        {
            lock (_gate)
                if (--entry.Users == 0 && entry.Retired) Release(entry);
        }
    }

    public void Retain(IReadOnlySet<(string Model, int InputSize)> retained)
    {
        lock (_gate) Prune(retained);
    }

    private void Prune(IReadOnlySet<(string Model, int InputSize)> retained)
    {
        foreach (var key in _entries.Keys.ToArray())
        {
            if (retained.Contains(key)) continue;
            Entry entry = _entries[key];
            _entries.Remove(key);
            entry.Retired = true;
            if (entry.Users == 0) Release(entry);
        }
    }

    private static void Release(Entry entry)
    {
        entry.Value.Dispose();
        entry.Serial.Dispose();
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            Prune(new HashSet<(string, int)>());
        }
    }
}
