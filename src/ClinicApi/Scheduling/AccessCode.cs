using System.Security.Cryptography;
using System.Text;

namespace ClinicApi.Scheduling;

/// <summary>
/// Code the patient receives when booking and uses to look up or cancel the appointment.
/// Only its hash is stored; the comparison runs in constant time.
/// </summary>
public static class AccessCode
{
    public const string Header = "X-Access-Code";

    // no 0/O or 1/I/L, so they aren't mixed up when typing
    internal const string Alphabet = "ABCDEFGHJKMNPQRSTUVWXYZ23456789";

    public static string Generate() => RandomNumberGenerator.GetString(Alphabet, 8);

    public static byte[] Hash(string code) =>
        SHA256.HashData(Encoding.UTF8.GetBytes(code.Trim().ToUpperInvariant()));

    public static bool Matches(string? code, byte[] hash) =>
        !string.IsNullOrWhiteSpace(code) && CryptographicOperations.FixedTimeEquals(Hash(code), hash);
}
