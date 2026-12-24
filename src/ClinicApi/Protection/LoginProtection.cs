namespace ClinicApi.Protection;

/// <summary>
/// Limits wrong passwords per username, adding up every address they come from.
/// Networks the user has already signed in from are not blocked, so nobody can lock the staff out.
/// </summary>
public sealed class LoginProtection(TimeProvider clock)
{
    public const int MaxFailures = 10;
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(15);
    public static readonly TimeSpan NetworkLifetime = TimeSpan.FromDays(30);

    private readonly UsageWindow _failures = new(clock, MaxFailures, Window);
    private readonly Lock _lock = new();
    private readonly Dictionary<(string Username, string Visitor), DateTimeOffset> _known = [];

    /// <returns>The result of <paramref name="signIn"/>, or Blocked if the attempt wasn't even evaluated.</returns>
    public (bool Blocked, T? Result) Try<T>(string? username, string visitor, Func<T?> signIn) where T : struct
    {
        var name = username?.Trim().ToLowerInvariant() ?? "";
        // counted before checking the password, so simultaneous attempts can't exceed the limit
        var use = _failures.Record(name);
        if (use is null && !IsKnown(name, visitor))
            return (true, null);

        var result = signIn();
        if (result is not null)
        {
            if (use is { } recorded)
                _failures.Release(name, recorded);
            lock (_lock)
                _known[(name, visitor)] = clock.GetUtcNow();
        }
        return (false, result);
    }

    private bool IsKnown(string username, string visitor)
    {
        lock (_lock)
            return _known.TryGetValue((username, visitor), out var signedIn)
                && clock.GetUtcNow() - signedIn < NetworkLifetime;
    }
}
