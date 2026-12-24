using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ClinicApi.Data;
using ClinicApi.Domain;
using ClinicApi.Protection;
using Microsoft.EntityFrameworkCore;

namespace ClinicApi.Security;

/// <summary>Names of the events written to the security log.</summary>
public static class SecurityEventTypes
{
    public const string LoginSucceeded = "login_succeeded";
    public const string LoginFailed = "login_failed";
    public const string Lockout = "lockout";
    public const string Logout = "logout";
    public const string LogoutAll = "logout_all";
    public const string Reauthenticated = "reauthenticated";
    public const string ReauthenticationFailed = "reauthentication_failed";
    public const string PasskeyRegistered = "passkey_registered";
    public const string PasskeyRemoved = "passkey_removed";
    public const string PasskeyUsed = "passkey_used";
    public const string PasskeyRejected = "passkey_rejected";
    public const string AppointmentCancelledByClinic = "appointment_cancelled_by_clinic";
    public const string TimeOffCreated = "time_off_created";
    public const string TimeOffRemoved = "time_off_removed";
}

/// <param name="Intact">The chain is complete and no record was changed.</param>
/// <param name="FirstBroken">Sequence of the first record that doesn't match, if any.</param>
public sealed record ChainVerification(bool Intact, long Total, long? FirstBroken);

/// <summary>
/// Append-only security log, chained by hash: each record stores SHA-256(previous hash + its own canonical content).
/// In the database, triggers reject UPDATE and DELETE on the table.
/// </summary>
public sealed class SecurityLog(ClinicDbContext db, TimeProvider clock, IHttpContextAccessor http, Visitor visitor)
{
    public const string GenesisHash = "0000000000000000000000000000000000000000000000000000000000000000";

    // one write at a time: two concurrent writes would pick the same "previous" record
    private static readonly SemaphoreSlim Queue = new(1, 1);

    /// <summary>Writes the event right away, in its own save. Call it after saving the change it describes.</summary>
    public async Task WriteAsync(string type, string? username, string? detail = null, CancellationToken ct = default)
    {
        var ip = http.HttpContext is { } ctx ? visitor.AddressOf(ctx)?.ToString() : null;
        await Queue.WaitAsync(ct);
        try
        {
            var last = await db.SecurityEvents.AsNoTracking().OrderByDescending(e => e.Sequence)
                .Select(e => new { e.Sequence, e.Hash }).FirstOrDefaultAsync(ct);
            var entry = new SecurityEvent
            {
                Sequence = (last?.Sequence ?? 0) + 1,
                OccurredAtUtc = clock.GetUtcNow().UtcDateTime,
                Type = type,
                Username = Truncate(username, 50),
                Ip = Truncate(ip, 45),
                Detail = Truncate(detail, 100),
                PreviousHash = last?.Hash ?? GenesisHash,
                Hash = "",
            };
            entry.Hash = ComputeHash(entry);
            db.SecurityEvents.Add(entry);
            await db.SaveChangesAsync(ct);
            db.Entry(entry).State = EntityState.Detached;
        }
        finally
        {
            Queue.Release();
        }
    }

    /// <summary>Walks the whole chain and recomputes each hash.</summary>
    public async Task<ChainVerification> VerifyAsync(CancellationToken ct = default)
    {
        var (previous, expected, total) = (GenesisHash, 1L, 0L);
        await foreach (var e in db.SecurityEvents.AsNoTracking().OrderBy(e => e.Sequence).AsAsyncEnumerable().WithCancellation(ct))
        {
            total++;
            if (e.Sequence != expected || e.PreviousHash != previous || e.Hash != ComputeHash(e))
                return new(false, total, expected);
            (previous, expected) = (e.Hash, expected + 1);
        }
        return new(true, total, null);
    }

    /// <summary>SHA-256 of the previous hash plus the content in canonical form (JSON array, ISO 8601 UTC date).</summary>
    public static string ComputeHash(SecurityEvent e)
    {
        var date = DateTime.SpecifyKind(e.OccurredAtUtc, DateTimeKind.Utc)
            .ToString("yyyy-MM-dd'T'HH:mm:ss.fffffff'Z'", CultureInfo.InvariantCulture);
        var content = JsonSerializer.Serialize(new object?[] { e.Sequence, date, e.Type, e.Username, e.Ip, e.Detail });
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(e.PreviousHash + "\n" + content)));
    }

    private static string? Truncate(string? text, int max) => text?.Length > max ? text[..max] : text;
}
