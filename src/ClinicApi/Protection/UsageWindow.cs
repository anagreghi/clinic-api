namespace ClinicApi.Protection;

/// <summary>Counts uses per key over a sliding time window. Kept in memory: restarting the API resets it.</summary>
public sealed class UsageWindow(TimeProvider clock, int limit, TimeSpan window)
{
    private readonly Lock _lock = new();
    private readonly Dictionary<string, List<DateTimeOffset>> _uses = [];
    private DateTimeOffset _nextCleanup;

    /// <summary>Records a use now. Returns null if the key has already reached the limit in this window.</summary>
    public DateTimeOffset? Record(string key)
    {
        lock (_lock)
        {
            var now = clock.GetUtcNow();
            CleanUp(now);
            if (!_uses.TryGetValue(key, out var uses))
                _uses[key] = uses = [];
            uses.RemoveAll(u => u <= now - window);
            if (uses.Count >= limit)
                return null;
            uses.Add(now);
            return now;
        }
    }

    /// <summary>Whether the key has reached the limit in this window.</summary>
    public bool IsFull(string key)
    {
        lock (_lock)
        {
            var since = clock.GetUtcNow() - window;
            return _uses.TryGetValue(key, out var uses) && uses.Count(u => u > since) >= limit;
        }
    }

    /// <summary>Undoes a recorded use when the operation didn't happen after all.</summary>
    public void Release(string key, DateTimeOffset use)
    {
        lock (_lock)
        {
            if (_uses.TryGetValue(key, out var uses))
                uses.Remove(use);
        }
    }

    // without this, every new key would take up memory forever
    private void CleanUp(DateTimeOffset now)
    {
        if (now < _nextCleanup)
            return;
        _nextCleanup = now + window;
        foreach (var (key, uses) in _uses)
            if (uses.All(u => u <= now - window))
                _uses.Remove(key);
    }
}
