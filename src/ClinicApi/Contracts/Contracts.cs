using System.ComponentModel.DataAnnotations;
using ClinicApi.Domain;

namespace ClinicApi.Contracts;

public sealed class NewAppointmentRequest
{
    /// <example>individual</example>
    [Required(ErrorMessage = "Please choose a service.")]
    public string? ServiceId { get; set; }

    /// <example>marina</example>
    [Required(ErrorMessage = "Please choose a professional.")]
    public string? ProfessionalId { get; set; }

    /// <summary>Clinic local date and time, without an offset. E.g. 2026-12-16T14:00:00</summary>
    [Required(ErrorMessage = "Please enter the date and time.")]
    public DateTime? Start { get; set; }

    public AppointmentMode Mode { get; set; } = AppointmentMode.InPerson;

    [Required(ErrorMessage = "Please enter your name.")]
    [StringLength(100, MinimumLength = 3, ErrorMessage = "The name must be between 3 and 100 characters long.")]
    public string? Name { get; set; }

    [Required(ErrorMessage = "Please enter your email address.")]
    [EmailAddress(ErrorMessage = "Please enter a valid email address.")]
    [StringLength(200)]
    public string? Email { get; set; }

    /// <summary>Brazilian phone number with area code.</summary>
    /// <example>(43) 99999-9999</example>
    [Required(ErrorMessage = "Please enter your phone number.")]
    [RegularExpression(@"^\(?\d{2}\)?[\s-]?9?\d{4}[\s-]?\d{4}$",
        ErrorMessage = "Please enter the phone number with its area code, e.g. (43) 99999-9999.")]
    public string? Phone { get; set; }

    [StringLength(500, ErrorMessage = "The message can be at most 500 characters long.")]
    public string? Message { get; set; }

    /// <summary>Consent to the use of personal data for the booking, as required by LGPD (Brazil's data protection law).</summary>
    [MustBeTrue(ErrorMessage = "You must consent to the use of your data for the booking (LGPD).")]
    public bool PrivacyConsent { get; set; }
}

[AttributeUsage(AttributeTargets.Property)]
public sealed class MustBeTrueAttribute : ValidationAttribute
{
    public override bool IsValid(object? value) => value is true;
}

public sealed record ServiceResponse(
    string Id, string Name, string Description, int DurationMinutes, decimal Price, bool AllowsOnline);

public sealed record WorkingHoursResponse(DayOfWeek Day, string Start, string End);

public sealed record ProfessionalResponse(
    string Id, string Name, string License, string Approach, string Bio,
    IReadOnlyList<string> Services, IReadOnlyList<WorkingHoursResponse> WorkingHours);

public sealed record ProfessionalSlotsResponse(string ProfessionalId, string Name, IReadOnlyList<string> Slots);

public sealed record AvailableDayResponse(DateOnly Date, DayOfWeek DayOfWeek, IReadOnlyList<ProfessionalSlotsResponse> Professionals);

public sealed record AvailabilityResponse(string ServiceId, int DurationMinutes, IReadOnlyList<AvailableDayResponse> Days);

public sealed record AppointmentResponse(
    string Protocol,
    AppointmentStatus Status,
    ServiceResponse Service,
    string ProfessionalId,
    string Professional,
    DateTime Start,
    DateTime End,
    AppointmentMode Mode,
    string PatientName,
    DateTime CancellableUntil);

public sealed record AppointmentCreatedResponse(AppointmentResponse Appointment, string AccessCode, string Notice);

public static class Mapping
{
    public static ServiceResponse ToResponse(this Service s) =>
        new(s.Id, s.Name, s.Description, s.DurationMinutes, s.Price, s.AllowsOnline);

    public static ProfessionalResponse ToResponse(this Professional p) =>
        new(p.Id, p.Name, p.License, p.Approach, p.Bio,
            p.Services.Select(s => s.ServiceId).Order().ToList(),
            p.WorkingHours.OrderBy(h => h.Day).ThenBy(h => h.Start)
                .Select(h => new WorkingHoursResponse(h.Day, Time(h.Start), Time(h.End))).ToList());

    public static AppointmentResponse ToResponse(this Appointment a, DateTime cancellableUntil) =>
        new(a.Protocol, a.Status, a.Service!.ToResponse(), a.ProfessionalId, a.Professional!.Name,
            a.Start, a.End, a.Mode, a.PatientName, cancellableUntil);

    public static string Time(TimeOnly t) => t.ToString("HH:mm");
}
