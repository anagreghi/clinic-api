using System.Collections.Concurrent;

namespace ClinicApi.Dashboard;

/// <summary>
/// Per-account lockout for password sign-in: 10 wrong passwords within 15 minutes pause password sign-in for that
/// username for 15 minutes. Usernames that don't exist are counted the same way, so the answer never reveals which
/// accounts exist. Passkeys keep working during a lockout. Kept in memory (it resets when the service restarts).
/// </summary>
public sealed class LoginLockout(TimeProvider clock)
{
    public const int MaxFailures = 10;
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(15);
    public static readonly TimeSpan Duration = TimeSpan.FromMinutes(15);

    private const int MaxTracked = 10_000; // the per-IP limit already slows attackers down; this only caps memory

    private sealed record Entry(IReadOnlyList<DateTimeOffset> Failures, DateTimeOffset? LockedUntil);

    private readonly ConcurrentDictionary<string, Entry> _entries = new(StringComparer.Ordinal);

    private DateTimeOffset Now => clock.GetUtcNow();

    public bool IsLocked(string username) =>
        _entries.TryGetValue(Key(username), out var e) && e.LockedUntil > Now;

    /// <returns>True if this failure locked the username.</returns>
    public bool RegisterFailure(string username)
    {
        if (_entries.Count >= MaxTracked)
            Purge();
        var now = Now;
        var entry = _entries.AddOrUpdate(Key(username),
            _ => new Entry([now], null),
            (_, e) => e.LockedUntil > now
                ? e
                : new Entry([.. e.Failures.Where(f => now - f < Window), now], null));
        if (entry.LockedUntil is not null || entry.Failures.Count < MaxFailures)
            return false;
        _entries[Key(username)] = new Entry([], now + Duration);
        return true;
    }

    public void Reset(string username) => _entries.TryRemove(Key(username), out _);

    private void Purge()
    {
        var now = Now;
        foreach (var (key, e) in _entries)
            if (!(e.LockedUntil > now) && e.Failures.All(f => now - f >= Window))
                _entries.TryRemove(key, out _);
    }

    private static string Key(string username) => StaffAccounts.Normalize(username) ?? "";
}
