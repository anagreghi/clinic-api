namespace ClinicApi.Domain;

public enum AppointmentMode
{
    InPerson,
    Online,
}

public enum AppointmentStatus
{
    Confirmed,
    Cancelled,
}

public sealed class Service
{
    public required string Id { get; set; }
    public required string Name { get; set; }
    public required string Description { get; set; }
    public int DurationMinutes { get; set; }
    public decimal Price { get; set; }
    public bool AllowsOnline { get; set; }
    public int SortOrder { get; set; }
}

public sealed class Professional
{
    public required string Id { get; set; }
    public required string Name { get; set; }
    public required string License { get; set; }
    public required string Approach { get; set; }
    public required string Bio { get; set; }
    public List<WorkingHours> WorkingHours { get; set; } = [];
    public List<ProfessionalService> Services { get; set; } = [];
}

/// <summary>Time range in which the professional sees patients on a given weekday.</summary>
public sealed class WorkingHours
{
    public int Id { get; set; }
    public required string ProfessionalId { get; set; }
    public DayOfWeek Day { get; set; }
    public TimeOnly Start { get; set; }
    public TimeOnly End { get; set; }
}

/// <summary>Which services each professional offers.</summary>
public sealed class ProfessionalService
{
    public required string ProfessionalId { get; set; }
    public required string ServiceId { get; set; }
}

/// <summary>
/// Period in which the professional is unavailable. The times apply to every day in the period; without them, it covers the whole day.
/// </summary>
public sealed class TimeOff
{
    public int Id { get; set; }
    public required string ProfessionalId { get; set; }
    public DateOnly From { get; set; }
    public DateOnly To { get; set; }
    public TimeOnly? StartTime { get; set; }
    public TimeOnly? EndTime { get; set; }

    /// <summary>Touching doesn't count: time off until 2 PM still allows a session starting at 2 PM.</summary>
    public bool Overlaps(DateTime start, DateTime end)
    {
        var day = DateOnly.FromDateTime(start);
        return day >= From && day <= To
            && (StartTime is null || TimeOnly.FromDateTime(end) > StartTime)
            && (EndTime is null || TimeOnly.FromDateTime(start) < EndTime);
    }
}

public sealed class Appointment
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public required string Protocol { get; set; }

    public required string ServiceId { get; set; }
    public Service? Service { get; set; }
    public required string ProfessionalId { get; set; }
    public Professional? Professional { get; set; }

    /// <summary>Clinic local time.</summary>
    public DateTime Start { get; set; }
    public DateTime End { get; set; }
    public AppointmentMode Mode { get; set; }
    public AppointmentStatus Status { get; set; } = AppointmentStatus.Confirmed;

    public required string PatientName { get; set; }
    public required string Email { get; set; }
    public required string Phone { get; set; }
    public string? Message { get; set; }

    /// <summary>SHA-256 of the access code; the code itself is only shown to the patient once, on creation.</summary>
    public required byte[] AccessCodeHash { get; set; }

    public DateTime CreatedAtUtc { get; set; }
    public DateTime? CancelledAtUtc { get; set; }
}
