using System.Security.Cryptography;
using System.Text.Json;
using ClinicApi.Contracts;
using ClinicApi.Data;
using ClinicApi.Domain;
using ClinicApi.Security;
using Fido2NetLib;
using Fido2NetLib.Objects;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace ClinicApi.Dashboard;

/// <summary>Passkey settings (the <c>Passkeys</c> section).</summary>
public sealed class PasskeyOptions
{
    /// <summary>The website's domain, without scheme or port (WebAuthn "RP ID"). Empty turns passkeys off.</summary>
    public string? RpId { get; set; }

    /// <summary>Full origins the website is opened from, such as <c>https://anagreghi.github.io</c>.</summary>
    public string[] Origins { get; set; } = [];

    /// <summary>Name the browser shows when creating a passkey.</summary>
    public string RpName { get; set; } = "Acolher · Clinic dashboard";
}

/// <summary>The configured FIDO2 library, or null when passkeys aren't configured.</summary>
public sealed class Fido2Provider
{
    public Fido2Provider(PasskeyOptions options, bool development)
    {
        if (string.IsNullOrWhiteSpace(options.RpId))
            return;
        var rpId = options.RpId.Trim().ToLowerInvariant();
        if (options.Origins.Length == 0)
            throw new InvalidOperationException($"Passkeys:Origins must list the website's origins (e.g. https://{rpId}).");
        foreach (var origin in options.Origins)
        {
            // HTTPS (or localhost in development) and within the RP ID's domain
            if (!Uri.TryCreate(origin, UriKind.Absolute, out var uri) || uri.AbsolutePath != "/" || origin.EndsWith('/')
                || !(uri.Scheme == Uri.UriSchemeHttps || (development && uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback))
                || !(uri.Host == rpId || uri.Host.EndsWith("." + rpId, StringComparison.Ordinal)))
                throw new InvalidOperationException($"Passkeys:Origins has an invalid origin for the RP ID {rpId}: {origin}");
        }

        RpId = rpId;
        Fido = new Fido2(new Fido2Configuration
        {
            RPID = rpId,
            RPName = options.RpName,
            Origins = options.Origins.ToHashSet(StringComparer.Ordinal),
            Timeout = (uint)PasskeyService.ChallengeLifetime.TotalMilliseconds,
        });
    }

    public IFido2? Fido { get; }
    public string? RpId { get; }
}

/// <summary>
/// Registers and uses passkeys (WebAuthn/FIDO2) with mandatory user verification (biometrics, PIN or device
/// password). Each challenge is kept on the server for 5 minutes, works once, and only for the purpose (and user)
/// it was created for.
/// </summary>
public sealed class PasskeyService(
    ClinicDbContext db,
    Fido2Provider provider,
    StaffAccounts accounts,
    IMemoryCache challenges,
    TimeProvider clock,
    SecurityLog log,
    ILogger<PasskeyService> logger)
{
    public const int MaxPerUser = 10;
    public const int NameLength = 60;
    public static readonly TimeSpan ChallengeLifetime = TimeSpan.FromMinutes(5);

    private const string Registration = "registration", SignIn = "sign-in", Reauthentication = "reauthentication";

    private sealed record Challenge(string Purpose, string? Username, string Options, DateTimeOffset ExpiresAt = default);

    public bool IsAvailable => provider.Fido is not null;

    private IFido2 Fido => provider.Fido ?? throw new InvalidOperationException("Passkeys aren't configured.");
    private DateTime UtcNow => clock.GetUtcNow().UtcDateTime;

    public async Task<List<PasskeyResponse>> ListAsync(DashboardUser user, CancellationToken ct) =>
        await db.Passkeys.AsNoTracking().Where(p => p.Username == user.Username).OrderBy(p => p.CreatedAtUtc)
            .Select(p => new PasskeyResponse(p.Id, p.Name, Utc(p.CreatedAtUtc), p.LastUsedAtUtc == null ? null : Utc(p.LastUsedAtUtc.Value), p.BackedUp))
            .ToListAsync(ct);

    /// <returns>Null when the user already has the maximum number of passkeys.</returns>
    public async Task<PasskeyOptionsResponse?> RegistrationOptionsAsync(DashboardUser user, CancellationToken ct)
    {
        var existing = await db.Passkeys.AsNoTracking().Where(p => p.Username == user.Username).ToListAsync(ct);
        if (existing.Count >= MaxPerUser)
            return null;

        var options = Fido.RequestNewCredential(new RequestNewCredentialParams
        {
            User = new Fido2User
            {
                // random handle, the same for all of the user's passkeys; never the username itself
                Id = existing.FirstOrDefault()?.UserHandle ?? RandomNumberGenerator.GetBytes(32),
                Name = user.Username,
                DisplayName = user.Username,
            },
            // the same authenticator isn't registered twice
            ExcludeCredentials = existing.Select(Descriptor).ToList(),
            AuthenticatorSelection = new AuthenticatorSelection
            {
                // discoverable credential: sign in without typing the username
                ResidentKey = ResidentKeyRequirement.Required,
                UserVerification = UserVerificationRequirement.Required,
            },
            AttestationPreference = AttestationConveyancePreference.None,
        });
        return Store(new Challenge(Registration, user.Username, options.ToJson()));
    }

    /// <returns>The new passkey, or why it was refused.</returns>
    public async Task<(PasskeyResponse? Passkey, string? Error)> RegisterAsync(
        DashboardUser user, PasskeyRegistrationRequest request, CancellationToken ct)
    {
        if (Take(request.Id!, Registration, user.Username) is not { } challenge)
            return (null, "The registration request has expired. Please try again.");
        try
        {
            var response = JsonSerializer.Deserialize<AuthenticatorAttestationRawResponse>(request.Response!)
                ?? throw new JsonException("Empty response.");
            var options = CredentialCreateOptions.FromJson(challenge.Options);
            var credential = await Fido.MakeNewCredentialAsync(new MakeNewCredentialParams
            {
                AttestationResponse = response,
                OriginalOptions = options,
                IsCredentialIdUniqueToUserCallback = async (p, c) => !await db.Passkeys.AnyAsync(x => x.CredentialId == p.CredentialId, c),
            }, ct);

            if (await db.Passkeys.CountAsync(p => p.Username == user.Username, ct) >= MaxPerUser)
                return (null, "You already have the maximum number of passkeys. Remove one first.");
            var passkey = new Passkey
            {
                Username = user.Username,
                UserHandle = options.User.Id,
                Name = request.Name!.Trim(),
                CredentialId = credential.Id,
                PublicKey = credential.PublicKey,
                SignCount = credential.SignCount,
                Transports = credential.Transports is { Length: > 0 } t ? string.Join(',', t.Select(TransportName)) : null,
                BackedUp = credential.IsBackedUp,
                CreatedAtUtc = UtcNow,
            };
            db.Passkeys.Add(passkey);
            await db.SaveChangesAsync(ct);
            await log.WriteAsync(SecurityEventTypes.PasskeyRegistered, user.Username, $"passkey #{passkey.Id}", ct);
            return (new PasskeyResponse(passkey.Id, passkey.Name, passkey.CreatedAtUtc, null, passkey.BackedUp), null);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            logger.LogWarning("Passkey registration refused: {Reason}", e.Message);
            return (null, "The passkey couldn't be registered. Please try again.");
        }
    }

    /// <returns>False when it doesn't exist or belongs to someone else.</returns>
    public async Task<bool> RemoveAsync(DashboardUser user, int id, CancellationToken ct)
    {
        // the owner check is part of the query: nobody reaches someone else's passkey
        var removed = await db.Passkeys.Where(p => p.Id == id && p.Username == user.Username).ExecuteDeleteAsync(ct);
        if (removed == 0)
            return false;
        await log.WriteAsync(SecurityEventTypes.PasskeyRemoved, user.Username, $"passkey #{id}", ct);
        return true;
    }

    /// <summary>Challenge to sign in without typing the username: the browser offers this site's passkeys.</summary>
    public PasskeyOptionsResponse SignInOptions()
    {
        var options = Fido.GetAssertionOptions(new GetAssertionOptionsParams
        {
            AllowedCredentials = [],
            UserVerification = UserVerificationRequirement.Required,
        });
        return Store(new Challenge(SignIn, null, options.ToJson()));
    }

    /// <returns>The passkey's owner, or null if the response doesn't check out.</returns>
    public async Task<DashboardUser?> SignInAsync(PasskeyAssertionRequest request, CancellationToken ct)
    {
        if (Take(request.Id!, SignIn, null) is not { } challenge)
            return null;
        return await VerifyAsync(challenge, request.Response!, null, ct) is { } passkey
            ? accounts.Find(passkey.Username)
            : null;
    }

    /// <returns>Null when the user has no passkey.</returns>
    public async Task<PasskeyOptionsResponse?> ReauthenticationOptionsAsync(DashboardUser user, CancellationToken ct)
    {
        var mine = await db.Passkeys.AsNoTracking().Where(p => p.Username == user.Username).ToListAsync(ct);
        if (mine.Count == 0)
            return null;
        var options = Fido.GetAssertionOptions(new GetAssertionOptionsParams
        {
            AllowedCredentials = mine.Select(Descriptor).ToList(),
            UserVerification = UserVerificationRequirement.Required,
        });
        return Store(new Challenge(Reauthentication, user.Username, options.ToJson()));
    }

    public async Task<bool> ReauthenticateAsync(DashboardUser user, PasskeyAssertionRequest request, CancellationToken ct) =>
        Take(request.Id!, Reauthentication, user.Username) is { } challenge
        && await VerifyAsync(challenge, request.Response!, user.Username, ct) is not null;

    private async Task<Passkey?> VerifyAsync(Challenge challenge, string responseJson, string? expectedUser, CancellationToken ct)
    {
        Passkey? passkey = null;
        try
        {
            var response = JsonSerializer.Deserialize<AuthenticatorAssertionRawResponse>(responseJson)
                ?? throw new JsonException("Empty response.");
            passkey = await db.Passkeys.SingleOrDefaultAsync(p => p.CredentialId == response.RawId, ct);
            if (passkey is null || (expectedUser is not null && passkey.Username != expectedUser))
                throw new InvalidOperationException("Unknown passkey, or someone else's.");
            // an account whose password was removed or disabled can't sign in with a passkey either
            if (accounts.Find(passkey.Username) is null)
                throw new InvalidOperationException("The account is disabled.");

            var owner = passkey;
            var result = await Fido.MakeAssertionAsync(new MakeAssertionParams
            {
                AssertionResponse = response,
                OriginalOptions = AssertionOptions.FromJson(challenge.Options),
                StoredPublicKey = passkey.PublicKey,
                StoredSignatureCounter = passkey.SignCount,
                IsUserHandleOwnerOfCredentialIdCallback = (p, _) => Task.FromResult(
                    p.UserHandle.AsSpan().SequenceEqual(owner.UserHandle) && p.CredentialId.AsSpan().SequenceEqual(owner.CredentialId)),
            }, ct);

            passkey.SignCount = result.SignCount;
            passkey.BackedUp = result.IsBackedUp;
            passkey.LastUsedAtUtc = UtcNow;
            await db.SaveChangesAsync(ct);
            await log.WriteAsync(SecurityEventTypes.PasskeyUsed, passkey.Username, $"passkey #{passkey.Id}; {challenge.Purpose}", ct);
            return passkey;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            logger.LogWarning("Passkey refused: {Reason}", e.Message);
            await log.WriteAsync(SecurityEventTypes.PasskeyRejected, passkey?.Username,
                passkey is null ? $"unknown passkey; {challenge.Purpose}" : $"passkey #{passkey.Id}; {challenge.Purpose}", ct);
            return null;
        }
    }

    private PasskeyOptionsResponse Store(Challenge challenge)
    {
        var id = RandomNumberGenerator.GetHexString(32, lowercase: true);
        // the cache drops it after 5 minutes; the expiry is also checked against the app's clock (TimeProvider)
        challenge = challenge with { ExpiresAt = clock.GetUtcNow() + ChallengeLifetime };
        challenges.Set(CacheKey(id), challenge, new MemoryCacheEntryOptions { AbsoluteExpirationRelativeToNow = ChallengeLifetime, Size = 1 });
        return new PasskeyOptionsResponse(id, challenge.Options);
    }

    /// <summary>Removes the challenge from the cache: each one works once, for the purpose and user it was created for.</summary>
    private Challenge? Take(string id, string purpose, string? username)
    {
        if (!challenges.TryGetValue(CacheKey(id), out Challenge? challenge) || challenge is null)
            return null;
        challenges.Remove(CacheKey(id));
        return challenge.Purpose == purpose && challenge.Username == username && clock.GetUtcNow() <= challenge.ExpiresAt
            ? challenge
            : null;
    }

    // SQLite gives dates back without a kind; they are stored in UTC
    private static DateTime Utc(DateTime value) => DateTime.SpecifyKind(value, DateTimeKind.Utc);

    private static string CacheKey(string id) => "passkey-challenge:" + id;

    private static PublicKeyCredentialDescriptor Descriptor(Passkey p) => new(
        PublicKeyCredentialType.PublicKey, p.CredentialId,
        p.Transports?.Split(',')
            .Select(t => Enum.TryParse<AuthenticatorTransport>(t.Replace("-", ""), true, out var v) ? v : (AuthenticatorTransport?)null)
            .OfType<AuthenticatorTransport>().ToArray());

    private static string TransportName(AuthenticatorTransport t) => JsonSerializer.Serialize(t).Trim('"');
}
