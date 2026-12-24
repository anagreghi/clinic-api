using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.DataProtection;

namespace ClinicApi.Dashboard;

/// <summary>Who signed in to the dashboard. Without a professional it's the admin, who sees everyone's schedule.</summary>
public sealed record DashboardUser(string Username, string? ProfessionalId)
{
    public bool IsAdmin => ProfessionalId is null;
}

/// <summary>
/// Staff access to the dashboard. The admin uses Dashboard:Password and each professional uses Dashboard:Passwords:{id}.
/// The password is exchanged for a signed token with an expiry. Users without a configured password can't sign in.
/// </summary>
public sealed class DashboardAccess(IConfiguration configuration, IDataProtectionProvider protection, TimeProvider clock)
{
    public const string Admin = "admin";
    public static readonly TimeSpan TokenLifetime = TimeSpan.FromHours(8);

    /// <param name="username">"admin" or the professional's id.</param>
    public (string Token, DateTime ExpiresAtUtc, DashboardUser User)? SignIn(string? username, string? password)
    {
        if (Identify(username) is not { } user || PasswordFor(user) is not { } expected || password is null
            || !CryptographicOperations.FixedTimeEquals(Hash(password), Hash(expected)))
            return null;

        var expires = clock.GetUtcNow().UtcDateTime + TokenLifetime;
        var signed = Protector(user, expected).Protect(expires.Ticks.ToString(CultureInfo.InvariantCulture));
        return ($"{user.Username}.{signed}", expires, user);
    }

    /// <returns>The token's owner, or null if the token is invalid or expired.</returns>
    public DashboardUser? Validate(string? authorization)
    {
        const string prefix = "Bearer ";
        if (authorization is null || !authorization.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            return null;

        var parts = authorization[prefix.Length..].Trim().Split('.', 2);
        if (parts.Length != 2)
            return null;
        if (Identify(parts[0]) is not { } user || PasswordFor(user) is not { } password)
            return null;

        try
        {
            var ticks = Protector(user, password).Unprotect(parts[1]);
            return long.Parse(ticks, CultureInfo.InvariantCulture) > clock.GetUtcNow().UtcDateTime.Ticks ? user : null;
        }
        catch (Exception e) when (e is CryptographicException or FormatException)
        {
            return null;
        }
    }

    private static DashboardUser? Identify(string? username)
    {
        if (string.IsNullOrWhiteSpace(username))
            return null;
        var id = username.Trim().ToLowerInvariant();
        return new DashboardUser(id, id == Admin ? null : id);
    }

    private string? PasswordFor(DashboardUser user)
    {
        var password = configuration[user.IsAdmin ? "Dashboard:Password" : $"Dashboard:Passwords:{user.ProfessionalId}"];
        return string.IsNullOrWhiteSpace(password) ? null : password;
    }

    // username and password are part of the key: changing the username in the token or changing the password invalidates it
    private IDataProtector Protector(DashboardUser user, string password) =>
        protection.CreateProtector("Dashboard", user.Username, Convert.ToHexString(Hash(password)));

    // compares hashes so that timing doesn't even depend on the password length
    private static byte[] Hash(string text) => SHA256.HashData(Encoding.UTF8.GetBytes(text));
}
