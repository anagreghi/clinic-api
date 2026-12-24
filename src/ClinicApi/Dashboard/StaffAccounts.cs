using System.Security.Cryptography;
using System.Text;
using ClinicApi.Security;

namespace ClinicApi.Dashboard;

/// <summary>Who signed in to the dashboard. Without a professional it's the admin, who sees everyone's schedule.</summary>
public sealed record DashboardUser(string Username, string? ProfessionalId)
{
    public bool IsAdmin => ProfessionalId is null;
}

/// <summary>
/// Staff accounts. The admin uses Dashboard:Password and each professional uses Dashboard:Passwords:{id}; the values
/// come from environment variables (Render → Environment), never from the repository. On startup every configured
/// password is checked: shorter than 15 or longer than 128 characters, or found in a known breach, and that account
/// stays disabled (a warning is logged, never the password). Users without a valid password can't sign in at all,
/// not even with a passkey: removing or replacing the variable is how access is revoked.
/// </summary>
public sealed class StaffAccounts(IConfiguration configuration, IPwnedPasswordChecker pwned, ILogger<StaffAccounts> log)
{
    public const string Admin = "admin";
    public const int MinimumLength = 15;
    public const int MaximumLength = 128;

    // compared when the username doesn't exist, so the answer takes the same time
    private static readonly byte[] Decoy = SHA256.HashData(RandomNumberGenerator.GetBytes(32));

    // SHA-256 of each enabled account's password: only used for a constant-time comparison
    private Dictionary<string, byte[]> _accounts = new(StringComparer.Ordinal);

    public IReadOnlyCollection<string> Enabled => _accounts.Keys;

    /// <summary>Reads and checks the configured passwords. Runs once, on startup.</summary>
    public async Task LoadAsync(CancellationToken ct = default)
    {
        var configured = new List<(string Username, string Password)>();
        if (configuration["Dashboard:Password"] is { } admin && !string.IsNullOrWhiteSpace(admin))
            configured.Add((Admin, admin));
        foreach (var entry in configuration.GetSection("Dashboard:Passwords").GetChildren())
        {
            var username = Normalize(entry.Key);
            if (username is null || username == Admin || string.IsNullOrWhiteSpace(entry.Value))
                continue;
            configured.Add((username, entry.Value));
        }

        var checks = configured.Select(async c =>
        {
            if (c.Password.Length < MinimumLength || c.Password.Length > MaximumLength)
            {
                log.LogWarning("The dashboard password of {Username} must be {Min} to {Max} characters long: this account is disabled.",
                    c.Username, MinimumLength, MaximumLength);
                return null;
            }
            if (await pwned.IsPwnedAsync(c.Password, ct))
            {
                log.LogWarning("The dashboard password of {Username} appears in known data breaches: this account is disabled until the password is replaced.",
                    c.Username);
                return null;
            }
            return ((string, byte[])?)(c.Username, Digest(c.Password));
        });

        _accounts = (await Task.WhenAll(checks)).OfType<(string Username, byte[] Digest)>()
            .ToDictionary(a => a.Username, a => a.Digest, StringComparer.Ordinal);
        if (_accounts.Count == 0)
            log.LogWarning("No dashboard account is enabled: set Dashboard__Password (and Dashboard__Passwords__<id>) with 15 or more characters.");
    }

    /// <returns>The enabled account with this username, or null.</returns>
    public DashboardUser? Find(string? username) =>
        Normalize(username) is { } name && _accounts.ContainsKey(name) ? ToUser(name) : null;

    /// <returns>The account, or null for a wrong password or a username that doesn't exist (same time in both cases).</returns>
    public DashboardUser? Verify(string? username, string? password)
    {
        var name = Normalize(username);
        var expected = name is not null && _accounts.TryGetValue(name, out var digest) ? digest : Decoy;
        var matches = CryptographicOperations.FixedTimeEquals(Digest(password ?? ""), expected);
        return matches && expected != Decoy ? ToUser(name!) : null;
    }

    public static string? Normalize(string? username) =>
        string.IsNullOrWhiteSpace(username) ? null : username.Trim().ToLowerInvariant();

    private static DashboardUser ToUser(string username) => new(username, username == Admin ? null : username);

    private static byte[] Digest(string text) => SHA256.HashData(Encoding.UTF8.GetBytes(text));
}
