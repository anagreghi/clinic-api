using System.Security.Cryptography;
using System.Text;

namespace ClinicApi.Security;

/// <summary>Checks whether a password has already appeared in known data breaches.</summary>
public interface IPwnedPasswordChecker
{
    /// <returns>True only when the password is known to have leaked. If the service doesn't answer, false.</returns>
    Task<bool> IsPwnedAsync(string password, CancellationToken ct);
}

/// <summary>
/// Queries the Have I Been Pwned range API (k-anonymity): only the first 5 hex characters of the password's SHA-1
/// leave the server, and the rest is compared here. With <c>Add-Padding</c>, the response size doesn't reveal the
/// range either. If the API is down or slow (3 s timeout), the password is accepted and a warning is logged.
/// </summary>
public sealed class HaveIBeenPwnedChecker(HttpClient http, ILogger<HaveIBeenPwnedChecker> log) : IPwnedPasswordChecker
{
    public const string ClientName = "pwned-passwords";
    public static readonly Uri BaseAddress = new("https://api.pwnedpasswords.com/");
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(3);

    public async Task<bool> IsPwnedAsync(string password, CancellationToken ct)
    {
        var sha1 = Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(password)));
        var (prefix, suffix) = (sha1[..5], sha1[5..]);
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, $"range/{prefix}");
            request.Headers.Add("Add-Padding", "true");
            using var response = await http.SendAsync(request, ct);
            response.EnsureSuccessStatusCode();
            var body = await response.Content.ReadAsStringAsync(ct);
            foreach (var line in body.Split('\n'))
            {
                // "SUFFIX:COUNT"; padding lines have a count of 0
                var parts = line.Trim().Split(':');
                if (parts.Length == 2 && parts[0].Equals(suffix, StringComparison.OrdinalIgnoreCase)
                    && int.TryParse(parts[1], out var count) && count > 0)
                    return true;
            }
            return false;
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            log.LogWarning("Couldn't check the breached passwords list ({Error}); the password was accepted without that check.",
                e.GetType().Name);
            return false;
        }
    }
}
