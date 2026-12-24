namespace ClinicApi.Domain;

/// <summary>
/// A staff member's passkey (WebAuthn/FIDO2). Only the public key is stored: the private key never leaves the
/// phone, computer or password manager.
/// </summary>
public sealed class Passkey
{
    public int Id { get; set; }

    /// <summary>"admin" or the professional's id: whose passkey this is.</summary>
    public required string Username { get; set; }

    /// <summary>Random WebAuthn user handle (not the username), the same for every passkey of the user.</summary>
    public required byte[] UserHandle { get; set; }

    /// <summary>Name chosen by the user, such as "phone" or "laptop".</summary>
    public required string Name { get; set; }

    public required byte[] CredentialId { get; set; }
    public required byte[] PublicKey { get; set; }

    /// <summary>The authenticator's signature counter; going backwards may mean a cloned key.</summary>
    public uint SignCount { get; set; }

    /// <summary>How the browser reaches the authenticator (internal, hybrid, usb...), comma-separated.</summary>
    public string? Transports { get; set; }

    /// <summary>True when the passkey is synced to the vendor's cloud (backed up).</summary>
    public bool BackedUp { get; set; }

    public DateTime CreatedAtUtc { get; set; }
    public DateTime? LastUsedAtUtc { get; set; }
}

/// <summary>
/// Append-only security event. Each record stores the hash of the previous one, so changing or deleting any of them
/// breaks the chain. Never stores passwords, tokens or patient details, nor the username typed in a failed attempt
/// for an account that doesn't exist.
/// </summary>
public sealed class SecurityEvent
{
    public long Id { get; set; }

    /// <summary>Position in the chain, starting at 1, with no gaps.</summary>
    public long Sequence { get; set; }

    public DateTime OccurredAtUtc { get; set; }
    public required string Type { get; set; }
    public string? Username { get; set; }
    public string? Ip { get; set; }
    public string? Detail { get; set; }

    /// <summary>SHA-256 (hex) of the previous record; zeros for the first one.</summary>
    public required string PreviousHash { get; set; }

    /// <summary>SHA-256 (hex) of <see cref="PreviousHash"/> plus this record's canonical content.</summary>
    public required string Hash { get; set; }
}
