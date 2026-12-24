using ClinicApi.Contracts;
using ClinicApi.Data;
using ClinicApi.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace ClinicApi.Scheduling;

/// <summary>Scheduling rules: free slots, booking, lookup and cancellation of sessions.</summary>
public sealed class SchedulingService(ClinicDbContext db, TimeProvider clock, IOptions<SchedulingOptions> options)
{
    // serialises "check the slot is free + save" within the process; the unique index in the
    // database is the second barrier against double booking
    private static readonly SemaphoreSlim Lock = new(1, 1);

    private readonly SchedulingOptions _rules = options.Value;
    private readonly TimeZoneInfo _timeZone = TimeZoneInfo.FindSystemTimeZoneById(options.Value.TimeZone);

    public DateTime LocalNow => TimeZoneInfo.ConvertTime(clock.GetUtcNow(), _timeZone).DateTime;
    private DateOnly Today => DateOnly.FromDateTime(LocalNow);
    private bool IsOpen(DateOnly date) => date >= Today && date <= Today.AddDays(_rules.DaysAhead);
    private static BookingResult SlotUnavailable => new BookingResult.Unavailable(
        "This time slot is not available. Call GET /api/availability to see the free slots.");
    private TimeSpan Buffer => TimeSpan.FromMinutes(_rules.BufferMinutes);

    public async Task<IReadOnlyList<DaySlots>> GetAvailabilityAsync(
        Service service, string? professionalId, DateOnly? onlyDate, CancellationToken ct)
    {
        var professionals = await db.Professionals.AsNoTracking()
            .Include(p => p.WorkingHours)
            .Where(p => p.Services.Any(s => s.ServiceId == service.Id))
            .Where(p => professionalId == null || p.Id == professionalId)
            .OrderBy(p => p.Name)
            .ToListAsync(ct);

        if (onlyDate is { } requested && !IsOpen(requested))
            return [];

        var first = onlyDate ?? Today;
        var last = onlyDate ?? Today.AddDays(_rules.DaysAhead);
        var ids = professionals.Select(p => p.Id).ToList();
        var busy = await GetBusyAsync(ids, first, last, ct);
        var timeOff = await GetTimeOffAsync(ids, first, last, ct);

        var result = new List<DaySlots>();
        for (var day = first; day <= last; day = day.AddDays(1))
        {
            foreach (var p in professionals)
            {
                var slots = BuildSlots(service, p, day, busy.GetValueOrDefault(p.Id, []), timeOff[p.Id]);
                if (slots.Count > 0)
                    result.Add(new DaySlots(day, p, slots));
            }
        }
        return result;
    }

    public async Task<BookingResult> BookAsync(NewAppointmentRequest request, CancellationToken ct)
    {
        var errors = new Dictionary<string, string[]>();
        var service = await db.Services.FindAsync([request.ServiceId], ct);
        var professional = await db.Professionals
            .Include(p => p.WorkingHours)
            .Include(p => p.Services)
            .FirstOrDefaultAsync(p => p.Id == request.ProfessionalId, ct);

        if (service is null)
            errors["serviceId"] = ["Service not found."];
        if (professional is null)
            errors["professionalId"] = ["Professional not found."];
        else if (service is not null && professional.Services.All(s => s.ServiceId != service.Id))
            errors["professionalId"] = [$"{professional.Name} does not offer {service.Name}."];
        if (service is { AllowsOnline: false } && request.Mode == AppointmentMode.Online)
            errors["mode"] = [$"{service.Name} is only available in person."];
        if (errors.Count > 0)
            return new BookingResult.Invalid(errors);

        var start = request.Start!.Value;
        var date = DateOnly.FromDateTime(start);

        if (!IsOpen(date))
            return SlotUnavailable;

        await Lock.WaitAsync(ct);
        try
        {
            var busy = await GetBusyAsync([professional!.Id], date, date, ct);
            var timeOff = await GetTimeOffAsync([professional.Id], date, date, ct);
            var free = BuildSlots(service!, professional, date,
                busy.GetValueOrDefault(professional.Id, []), timeOff[professional.Id]);
            if (!free.Contains(TimeOnly.FromDateTime(start)) || start.Second != 0 || start.Millisecond != 0)
                return SlotUnavailable;

            var code = AccessCode.Generate();
            var appointment = new Appointment
            {
                Protocol = await NewProtocolAsync(date, ct),
                ServiceId = service!.Id,
                Service = service,
                ProfessionalId = professional.Id,
                Professional = professional,
                Start = start,
                End = start.AddMinutes(service.DurationMinutes),
                Mode = request.Mode,
                PatientName = request.Name!.Trim(),
                Email = request.Email!.Trim(),
                Phone = request.Phone!.Trim(),
                Message = string.IsNullOrWhiteSpace(request.Message) ? null : request.Message.Trim(),
                AccessCodeHash = AccessCode.Hash(code),
                CreatedAtUtc = clock.GetUtcNow().UtcDateTime,
            };
            db.Appointments.Add(appointment);

            try
            {
                await db.SaveChangesAsync(ct);
            }
            catch (DbUpdateException)
            {
                return new BookingResult.Unavailable("This time slot has just been booked. Please choose another one.");
            }

            return new BookingResult.Created(appointment, code);
        }
        finally
        {
            Lock.Release();
        }
    }

    public async Task<Appointment?> FindAsync(string protocol, string? code, CancellationToken ct)
    {
        var appointment = await db.Appointments
            .Include(a => a.Service)
            .Include(a => a.Professional)
            .FirstOrDefaultAsync(a => a.Protocol == protocol.ToUpperInvariant(), ct);

        // a wrong code gets the same answer as an unknown protocol: it doesn't reveal which protocols exist
        return appointment is not null && AccessCode.Matches(code, appointment.AccessCodeHash) ? appointment : null;
    }

    public async Task<CancellationResult> CancelAsync(string protocol, string? code, CancellationToken ct)
    {
        var appointment = await FindAsync(protocol, code, ct);
        if (appointment is null)
            return new CancellationResult.NotFound();
        if (appointment.Status == AppointmentStatus.Cancelled)
            return new CancellationResult.NotAllowed("This appointment has already been cancelled.");
        if (LocalNow > CancellableUntil(appointment))
            return new CancellationResult.NotAllowed(
                $"Online cancellation is only possible up to {_rules.CancellationDeadlineHours} hours before the session. Please contact the clinic.");

        appointment.Status = AppointmentStatus.Cancelled;
        appointment.CancelledAtUtc = clock.GetUtcNow().UtcDateTime;
        await db.SaveChangesAsync(ct);
        return new CancellationResult.Cancelled(appointment);
    }

    /// <summary>Cancellation by the clinic staff: no access code or deadline required. Repeating the call changes nothing.</summary>
    /// <param name="onlyFor">Restricts to this professional's sessions; null allows any session.</param>
    public async Task<Appointment?> CancelByClinicAsync(string protocol, string? onlyFor, CancellationToken ct)
    {
        var appointment = await db.Appointments
            .Include(a => a.Service)
            .Include(a => a.Professional)
            .Where(a => onlyFor == null || a.ProfessionalId == onlyFor)
            .FirstOrDefaultAsync(a => a.Protocol == protocol.ToUpperInvariant(), ct);

        if (appointment is { Status: AppointmentStatus.Confirmed })
        {
            appointment.Status = AppointmentStatus.Cancelled;
            appointment.CancelledAtUtc = clock.GetUtcNow().UtcDateTime;
            await db.SaveChangesAsync(ct);
        }
        return appointment;
    }

    /// <summary>Removes the period from the open schedule. Sessions already booked in it remain valid and are counted in the result.</summary>
    public async Task<(TimeOff TimeOff, int BookedSessions)> AddTimeOffAsync(TimeOff timeOff, CancellationToken ct)
    {
        // same lock as booking: no booking can slip in between saving the time off and counting the sessions
        await Lock.WaitAsync(ct);
        try
        {
            db.TimeOff.Add(timeOff);
            await db.SaveChangesAsync(ct);

            var now = LocalNow;
            var from = timeOff.From.ToDateTime(TimeOnly.MinValue);
            var to = timeOff.To.AddDays(1).ToDateTime(TimeOnly.MinValue);
            var sessions = await db.Appointments.AsNoTracking()
                .Where(a => a.ProfessionalId == timeOff.ProfessionalId && a.Status == AppointmentStatus.Confirmed)
                .Where(a => a.Start >= from && a.Start < to && a.End > now)
                .Select(a => new { a.Start, a.End })
                .ToListAsync(ct);
            return (timeOff, sessions.Count(s => timeOff.Overlaps(s.Start, s.End)));
        }
        finally
        {
            Lock.Release();
        }
    }

    public DateTime CancellableUntil(Appointment appointment) =>
        appointment.Start.AddHours(-_rules.CancellationDeadlineHours);

    /// <summary>Builds the day's slot grid and removes what is in the past, too soon or conflicting.</summary>
    private List<TimeOnly> BuildSlots(
        Service service, Professional professional, DateOnly date, IReadOnlyList<(DateTime Start, DateTime End)> busy,
        IEnumerable<TimeOff> timeOff)
    {
        if (!IsOpen(date) || Holidays.IsHoliday(date))
            return [];

        var earliest = LocalNow.AddHours(_rules.MinimumNoticeHours);
        var duration = TimeSpan.FromMinutes(service.DurationMinutes);
        var step = duration + Buffer;
        var slots = new List<TimeOnly>();

        foreach (var hours in professional.WorkingHours.Where(h => h.Day == date.DayOfWeek))
        {
            for (var t = hours.Start.ToTimeSpan(); t + duration <= hours.End.ToTimeSpan(); t += step)
            {
                var start = date.ToDateTime(TimeOnly.FromTimeSpan(t));
                var end = start + duration;
                var conflicts = busy.Any(b => start < b.End + Buffer && b.Start < end + Buffer)
                    || timeOff.Any(o => o.Overlaps(start, end));
                if (start >= earliest && !conflicts)
                    slots.Add(TimeOnly.FromTimeSpan(t));
            }
        }

        slots.Sort();
        return slots;
    }

    private async Task<Dictionary<string, List<(DateTime Start, DateTime End)>>> GetBusyAsync(
        List<string> professionalIds, DateOnly from, DateOnly to, CancellationToken ct)
    {
        var start = from.ToDateTime(TimeOnly.MinValue);
        var end = to.AddDays(1).ToDateTime(TimeOnly.MinValue);
        var sessions = await db.Appointments.AsNoTracking()
            .Where(a => professionalIds.Contains(a.ProfessionalId) && a.Status == AppointmentStatus.Confirmed)
            .Where(a => a.Start < end && a.End > start)
            .Select(a => new { a.ProfessionalId, a.Start, a.End })
            .ToListAsync(ct);

        return sessions
            .GroupBy(s => s.ProfessionalId)
            .ToDictionary(g => g.Key, g => g.Select(s => (s.Start, s.End)).ToList());
    }

    private async Task<ILookup<string, TimeOff>> GetTimeOffAsync(
        List<string> professionalIds, DateOnly from, DateOnly to, CancellationToken ct) =>
        (await db.TimeOff.AsNoTracking()
            .Where(t => professionalIds.Contains(t.ProfessionalId) && t.From <= to && t.To >= from)
            .ToListAsync(ct)).ToLookup(t => t.ProfessionalId);

    private async Task<string> NewProtocolAsync(DateOnly date, CancellationToken ct)
    {
        while (true)
        {
            var protocol = $"ACL-{date:yyMMdd}-{System.Security.Cryptography.RandomNumberGenerator.GetString(AccessCode.Alphabet, 4)}";
            if (!await db.Appointments.AnyAsync(a => a.Protocol == protocol, ct))
                return protocol;
        }
    }
}
