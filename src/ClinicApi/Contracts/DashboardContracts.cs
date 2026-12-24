using System.ComponentModel.DataAnnotations;
using ClinicApi.Domain;

namespace ClinicApi.Contracts;

public sealed class LoginRequest
{
    /// <summary>"admin" or the professional's id.</summary>
    [Required(ErrorMessage = "Please enter the username.")]
    [StringLength(50)]
    public string? Username { get; set; }

    [Required(ErrorMessage = "Please enter the password.")]
    [StringLength(200)]
    public string? Password { get; set; }
}

/// <param name="Token">Send it as <c>Authorization: Bearer {token}</c>. Keep it in memory only.</param>
/// <param name="ExpiresAtUtc">The session ends then at the latest (12 hours), or earlier after 15 minutes without use.</param>
public sealed record LoginResponse(string Token, DateTime ExpiresAtUtc, string? ProfessionalId);

public sealed class ReauthenticateRequest
{
    [Required(ErrorMessage = "Please enter the password.")]
    [StringLength(200)]
    public string? Password { get; set; }
}

/// <param name="Id">Identifies the challenge on the server; it comes back with the browser's response.</param>
/// <param name="Options">WebAuthn options as JSON, passed unchanged to the browser.</param>
public sealed record PasskeyOptionsResponse(string Id, string Options);

/// <summary>The browser's answer to a sign-in or reauthentication challenge.</summary>
public sealed class PasskeyAssertionRequest
{
    [Required, StringLength(64)]
    public string? Id { get; set; }

    [Required, StringLength(16_384)]
    public string? Response { get; set; }
}

public sealed class PasskeyRegistrationRequest
{
    [Required, StringLength(64)]
    public string? Id { get; set; }

    [Required(ErrorMessage = "Please give the passkey a name, such as the device's name.")]
    [StringLength(60, ErrorMessage = "The name can be at most 60 characters long.")]
    public string? Name { get; set; }

    [Required, StringLength(16_384)]
    public string? Response { get; set; }
}

/// <param name="BackedUp">The passkey is synced to the vendor's cloud (iCloud, Google, a password manager).</param>
public sealed record PasskeyResponse(int Id, string Name, DateTime CreatedAtUtc, DateTime? LastUsedAtUtc, bool BackedUp);

public sealed record SecurityEventResponse(
    long Sequence, DateTime OccurredAtUtc, string Type, string? Username, string? Ip, string? Detail, string Hash);

/// <param name="ChainIntact">False if any record was changed or deleted outside the API.</param>
public sealed record SecurityLogResponse(bool ChainIntact, long Total, long? FirstBroken, IReadOnlyList<SecurityEventResponse> Events);

public sealed class NewTimeOffRequest : IValidatableObject
{
    /// <summary>Required for the admin; a professional always blocks their own schedule.</summary>
    [StringLength(30)]
    public string? ProfessionalId { get; set; }

    [Required(ErrorMessage = "Please enter the start date.")]
    public DateOnly? From { get; set; }

    [Required(ErrorMessage = "Please enter the end date.")]
    public DateOnly? To { get; set; }

    /// <summary>Applies to every day in the period. Without both times, the whole day is blocked.</summary>
    public TimeOnly? StartTime { get; set; }
    public TimeOnly? EndTime { get; set; }

    private const int MaxYear = 2200;

    public IEnumerable<ValidationResult> Validate(ValidationContext context)
    {
        if (To < From)
            yield return new("The end date cannot be before the start date.", [nameof(To)]);
        else if (From is { } from && To is { } to && to.DayNumber - from.DayNumber > 366)
            yield return new("The period can be at most one year long.", [nameof(To)]);
        if (To?.Year > MaxYear)
            yield return new("Please enter a valid end date.", [nameof(To)]);
        if (StartTime is null != EndTime is null)
            yield return new("Enter both times, or neither to block the whole day.", [nameof(EndTime)]);
        else if (EndTime <= StartTime)
            yield return new("The end time must be after the start time.", [nameof(EndTime)]);
    }
}

public sealed record TimeOffResponse(
    int Id, string ProfessionalId, DateOnly From, DateOnly To, TimeOnly? StartTime, TimeOnly? EndTime);

/// <param name="BookedSessions">Confirmed sessions within the period: they are not cancelled automatically.</param>
public sealed record TimeOffCreatedResponse(TimeOffResponse TimeOff, int BookedSessions);

public sealed record DashboardAppointmentResponse(
    string Protocol,
    AppointmentStatus Status,
    string Service,
    string ProfessionalId,
    string Professional,
    DateTime Start,
    DateTime End,
    AppointmentMode Mode,
    string PatientName,
    string Email,
    string Phone,
    string? Message);

public static class DashboardMapping
{
    public static TimeOffResponse ToResponse(this TimeOff t) =>
        new(t.Id, t.ProfessionalId, t.From, t.To, t.StartTime, t.EndTime);

    public static DashboardAppointmentResponse ToDashboard(this Appointment a) =>
        new(a.Protocol, a.Status, a.Service!.Name, a.ProfessionalId, a.Professional!.Name,
            a.Start, a.End, a.Mode, a.PatientName, a.Email, a.Phone, a.Message);
}
