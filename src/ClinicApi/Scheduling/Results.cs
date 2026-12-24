using ClinicApi.Domain;

namespace ClinicApi.Scheduling;

public abstract record BookingResult
{
    public sealed record Created(Appointment Appointment, string AccessCode) : BookingResult;
    public sealed record Invalid(Dictionary<string, string[]> Errors) : BookingResult;
    public sealed record Unavailable(string Reason) : BookingResult;
}

public abstract record CancellationResult
{
    public sealed record Cancelled(Appointment Appointment) : CancellationResult;
    public sealed record NotFound : CancellationResult;
    public sealed record NotAllowed(string Reason) : CancellationResult;
}

/// <summary>A professional's free slots on a given day.</summary>
public sealed record DaySlots(DateOnly Date, Professional Professional, IReadOnlyList<TimeOnly> Slots);
