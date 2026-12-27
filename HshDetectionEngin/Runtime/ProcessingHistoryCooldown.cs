namespace HshDetectionEngin;

/// <summary>Bounded, image-free repeat history independent of the visible history list.</summary>
internal sealed class ProcessingHistoryCooldown
{
    private const int MaxEntries = 16_384;
    private readonly object _gate = new();
    private readonly Dictionary<string, DateTime> _times = new(StringComparer.Ordinal);
    private readonly SortedSet<(DateTime Timestamp, string Key)> _expiry = new(
        Comparer<(DateTime Timestamp, string Key)>.Create((left, right) =>
            left.Timestamp != right.Timestamp ? left.Timestamp.CompareTo(right.Timestamp) : StringComparer.Ordinal.Compare(left.Key, right.Key)));

    public bool TryRecord(string? key, DateTime timestamp, int cooldownSeconds)
    {
        if (key is null) return true;
        timestamp = timestamp.ToUniversalTime();
        lock (_gate)
        {
            // Keep the maximum supported interval, so another task's shorter
            // cooldown (or a setting change) cannot erase this identity early.
            while (_expiry.Count > 0 && timestamp - _expiry.Min.Timestamp >= TimeSpan.FromHours(1))
                Evict();
            if (cooldownSeconds > 0 && _times.TryGetValue(key, out DateTime previous) &&
                timestamp - previous < TimeSpan.FromSeconds(cooldownSeconds)) return false;
            if (_times.Remove(key, out previous)) _expiry.Remove((previous, key));
            while (_times.Count >= MaxEntries) Evict();
            _times[key] = timestamp;
            _expiry.Add((timestamp, key));
            return true;
        }
    }

    private void Evict()
    {
        var entry = _expiry.Min;
        _expiry.Remove(entry);
        _times.Remove(entry.Key);
    }

    public void Clear(DateTime? fromUtc = null, DateTime? toUtc = null)
    {
        lock (_gate)
        {
            foreach (string key in _times.Where(pair => (!fromUtc.HasValue || pair.Value >= fromUtc.Value) &&
                         (!toUtc.HasValue || pair.Value <= toUtc.Value)).Select(pair => pair.Key).ToArray())
                _times.Remove(key);
            _expiry.Clear();
            foreach (var pair in _times) _expiry.Add((pair.Value, pair.Key));
        }
    }
}
