using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;

namespace ClinicApi.Dashboard;

public enum AuthenticationMethod
{
    Password,
    Passkey,
}

/// <param name="AuthenticatedAt">Last time the user proved who they are (sign-in or reauthentication).</param>
public sealed record StaffSession(
    DashboardUser User,
    DateTimeOffset CreatedAt,
    DateTimeOffset LastUsedAt,
    DateTimeOffset AuthenticatedAt,
    AuthenticationMethod Method);

/// <summary>A validated session and the key it's stored under (the token's SHA-256, never the token itself).</summary>
public sealed record CurrentSession(string Key, StaffSession Session);

/// <summary>
/// Dashboard sessions, in memory. The token is 256 random bits handed to the browser once; the server keeps only its
/// SHA-256, so a memory dump doesn't give away usable tokens. A session ends after 15 minutes without use or 12 hours
/// after sign-in, whichever comes first. Restarting the service signs everybody out.
/// </summary>
public sealed class SessionStore(TimeProvider clock)
{
    public static readonly TimeSpan IdleTimeout = TimeSpan.FromMinutes(15);
    public static readonly TimeSpan AbsoluteTimeout = TimeSpan.FromHours(12);
    public static readonly TimeSpan RecentAuthentication = TimeSpan.FromMinutes(10);

    private readonly ConcurrentDictionary<string, StaffSession> _sessions = new(StringComparer.Ordinal);

    private DateTimeOffset Now => clock.GetUtcNow();

    public (string Token, StaffSession Session) Create(DashboardUser user, AuthenticationMethod method)
    {
        PurgeExpired();
        var now = Now;
        var token = Base64Url(RandomNumberGenerator.GetBytes(32));
        var session = new StaffSession(user, now, now, now, method);
        _sessions[Key(token)] = session;
        return (token, session);
    }

    /// <summary>Finds the session for a token and marks it as used now.</summary>
    /// <returns>Null if the token is unknown, ended or expired.</returns>
    public CurrentSession? Use(string? token)
    {
        if (string.IsNullOrEmpty(token) || token.Length > 100)
            return null;
        var key = Key(token);
        while (_sessions.TryGetValue(key, out var session))
        {
            var now = Now;
            if (IsExpired(session, now))
            {
                _sessions.TryRemove(KeyValuePair.Create(key, session));
                return null;
            }
            var used = session with { LastUsedAt = now };
            if (_sessions.TryUpdate(key, used, session))
                return new CurrentSession(key, used);
        }
        return null;
    }

    /// <summary>Records that the user just proved who they are again, without creating a new session.</summary>
    public void MarkAuthenticated(string key, AuthenticationMethod method)
    {
        while (_sessions.TryGetValue(key, out var session))
        {
            var now = Now;
            if (_sessions.TryUpdate(key, session with { AuthenticatedAt = now, LastUsedAt = now, Method = method }, session))
                return;
        }
    }

    public bool IsRecentlyAuthenticated(StaffSession session) => Now - session.AuthenticatedAt <= RecentAuthentication;

    public DateTimeOffset ExpiresAt(StaffSession session) => session.CreatedAt + AbsoluteTimeout;

    public void End(string key) => _sessions.TryRemove(key, out _);

    /// <returns>How many sessions were ended.</returns>
    public int EndAll(string username)
    {
        var ended = 0;
        foreach (var (key, session) in _sessions)
            if (session.User.Username == username && _sessions.TryRemove(key, out _))
                ended++;
        return ended;
    }

    public int Count(string username) => _sessions.Values.Count(s => s.User.Username == username && !IsExpired(s, Now));

    private bool IsExpired(StaffSession s, DateTimeOffset now) =>
        now - s.LastUsedAt > IdleTimeout || now - s.CreatedAt > AbsoluteTimeout;

    private void PurgeExpired()
    {
        var now = Now;
        foreach (var (key, session) in _sessions)
            if (IsExpired(session, now))
                _sessions.TryRemove(KeyValuePair.Create(key, session));
    }

    private static string Key(string token) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
