using ClinicApi.Dashboard;

namespace ClinicApi.Protection;

public enum LoginOutcome
{
    Succeeded,
    Failed,
    /// <summary>This wrong password reached the limit and locked password sign-in for the username.</summary>
    LockedNow,
    /// <summary>Password sign-in for the username is locked: the password wasn't even checked.</summary>
    Locked,
}

/// <summary>
/// Per-account lockout for password sign-in: <see cref="MaxFailures"/> wrong passwords within <see cref="Window"/>,
/// adding up every address they come from, pause password sign-in for that username for <see cref="Duration"/>.
/// Usernames that don't exist are counted the same way, so the answer never reveals which accounts exist.
/// Passkeys keep working during a lockout, so nobody can lock the staff out of the dashboard.
/// Kept in memory: restarting the API resets it.
/// </summary>
public sealed class LoginProtection(TimeProvider clock)
{
    public const int MaxFailures = 10;
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(15);
    public static readonly TimeSpan Duration = TimeSpan.FromMinutes(15);

    private readonly UsageWindow _failures = new(clock, MaxFailures, Window);
    private readonly Lock _lock = new();
    private readonly Dictionary<string, DateTimeOffset> _lockedUntil = [];

    /// <summary>Runs <paramref name="check"/> (the password comparison) unless the username is locked.</summary>
    /// <returns>The outcome, and the result of <paramref name="check"/> when it succeeded.</returns>
    public (LoginOutcome Outcome, T? Result) Try<T>(string? username, Func<T?> check) where T : class
    {
        var name = StaffAccounts.Normalize(username) ?? "";
        if (IsLocked(name))
            return (LoginOutcome.Locked, null);
        // counted before checking the password, so simultaneous attempts can't exceed the limit
        if (_failures.Record(name) is not { } use)
            return (LoginOutcome.Locked, null);

        if (check() is { } result)
        {
            _failures.Release(name, use);
            return (LoginOutcome.Succeeded, result);
        }
        return (_failures.IsFull(name) && Lock(name) ? LoginOutcome.LockedNow : LoginOutcome.Failed, null);
    }

    private bool IsLocked(string name)
    {
        lock (_lock)
            return _lockedUntil.TryGetValue(name, out var until) && until > clock.GetUtcNow();
    }

    /// <returns>False if another attempt locked the username first.</returns>
    private bool Lock(string name)
    {
        lock (_lock)
        {
            var now = clock.GetUtcNow();
            if (_lockedUntil.TryGetValue(name, out var until) && until > now)
                return false;
            // without this, every locked username would take up memory forever
            foreach (var (key, expiry) in _lockedUntil)
                if (expiry <= now)
                    _lockedUntil.Remove(key);
            _lockedUntil[name] = now + Duration;
            return true;
        }
    }
}
