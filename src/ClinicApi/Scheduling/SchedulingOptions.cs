using System.ComponentModel.DataAnnotations;

namespace ClinicApi.Scheduling;

/// <summary>Configurable scheduling rules (the "Scheduling" section of appsettings).</summary>
public sealed class SchedulingOptions
{
    /// <summary>Clinic time zone (IANA). Every time in the API is local to this zone.</summary>
    [Required]
    public string TimeZone { get; set; } = "America/Sao_Paulo";

    [Range(0, 168)]
    public int MinimumNoticeHours { get; set; } = 12;

    [Range(1, 90)]
    public int DaysAhead { get; set; } = 21;

    /// <summary>Mandatory gap between one session and the next one of the same professional.</summary>
    [Range(0, 60)]
    public int BufferMinutes { get; set; } = 10;

    /// <summary>Patients can cancel up to this many hours before the session.</summary>
    [Range(0, 168)]
    public int CancellationDeadlineHours { get; set; } = 24;

    /// <summary>Maximum number of new bookings per IP address per minute.</summary>
    [Range(1, 10_000)]
    public int BookingsPerMinute { get; set; } = 5;

    /// <summary>Maximum number of sessions booked by the same visitor (IP address) in 24 hours.</summary>
    [Range(1, 10_000)]
    public int BookingsPerDay { get; set; } = 5;
}
