using ClinicApi.Contracts;
using ClinicApi.Data;
using ClinicApi.Notifications;
using ClinicApi.Protection;
using ClinicApi.Scheduling;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace ClinicApi.Endpoints;

public static class ClinicEndpoints
{
    public const string BookingRateLimit = "bookings";

    public static void MapClinic(this IEndpointRouteBuilder app)
    {
        var api = app.MapGroup("/api");

        api.MapGet("/services", ListServices)
            .WithTags("Clinic")
            .WithSummary("Lists the services offered");

        api.MapGet("/professionals", ListProfessionals)
            .WithTags("Clinic")
            .WithSummary("Lists the team, the services each professional offers and their working hours");

        api.MapGet("/availability", GetAvailability)
            .WithTags("Scheduling")
            .WithSummary("Free time slots for a service")
            .WithDescription(
                "Takes into account each professional's working hours, the service duration, the buffer between sessions, " +
                "national holidays (including movable ones), the minimum notice and the sessions already booked. " +
                "Without `date`, returns the upcoming days on which the schedule is open.");

        var appointments = api.MapGroup("/appointments").WithTags("Appointments");

        appointments.MapPost("/", Book)
            .RequireRateLimiting(BookingRateLimit)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .WithSummary("Books a session")
            .WithDescription("Returns the protocol and an access code, shown only in this response, " +
                             $"which must be sent in the `{AccessCode.Header}` header to look up or cancel the appointment.");

        appointments.MapGet("/{protocol}", GetAppointment)
            .WithName("GetAppointment")
            .WithSummary("Looks up an appointment")
            .WithDescription($"Requires the `{AccessCode.Header}` header.");

        appointments.MapPost("/{protocol}/cancel", Cancel)
            .WithSummary("Cancels an appointment")
            .WithDescription($"Requires the `{AccessCode.Header}` header. Allowed up to the cancellation deadline (default: 24 h before).");
    }

    private static async Task<Ok<List<ServiceResponse>>> ListServices(ClinicDbContext db, CancellationToken ct)
    {
        var services = await db.Services.AsNoTracking().OrderBy(s => s.SortOrder).ToListAsync(ct);
        return TypedResults.Ok(services.Select(s => s.ToResponse()).ToList());
    }

    private static async Task<Ok<List<ProfessionalResponse>>> ListProfessionals(ClinicDbContext db, CancellationToken ct)
    {
        var professionals = await db.Professionals.AsNoTracking()
            .Include(p => p.WorkingHours)
            .Include(p => p.Services)
            .OrderBy(p => p.Name)
            .ToListAsync(ct);
        return TypedResults.Ok(professionals.Select(p => p.ToResponse()).ToList());
    }

    private static async Task<Results<Ok<AvailabilityResponse>, NotFound<ProblemDetails>>> GetAvailability(
        string serviceId, string? professionalId, DateOnly? date,
        ClinicDbContext db, SchedulingService scheduling, CancellationToken ct)
    {
        var service = await db.Services.AsNoTracking().FirstOrDefaultAsync(s => s.Id == serviceId, ct);
        if (service is null)
            return NotFound("Service not found.");

        var slots = await scheduling.GetAvailabilityAsync(service, professionalId, date, ct);
        var days = slots
            .GroupBy(s => s.Date)
            .Select(g => new AvailableDayResponse(g.Key, g.Key.DayOfWeek,
                g.Select(s => new ProfessionalSlotsResponse(
                    s.Professional.Id, s.Professional.Name, s.Slots.Select(Mapping.Time).ToList())).ToList()))
            .ToList();

        return TypedResults.Ok(new AvailabilityResponse(service.Id, service.DurationMinutes, days));
    }

    private static async Task<Results<CreatedAtRoute<AppointmentCreatedResponse>, ValidationProblem, Conflict<ProblemDetails>, ProblemHttpResult>> Book(
        NewAppointmentRequest request, SchedulingService scheduling, BookingLimit limit, Visitor visitor,
        NotificationQueue notifications, ILogger<NotificationQueue> log, HttpContext http, CancellationToken ct)
    {
        http.Response.Headers.CacheControl = "no-store"; // personal data and access code

        var who = visitor.KeyFor(http);
        if (limit.Record(who) is not { } use)
            return TypedResults.Problem(
                "You have reached the daily booking limit. Please try again tomorrow or contact the clinic.",
                statusCode: StatusCodes.Status429TooManyRequests);

        BookingResult? result = null;
        try
        {
            result = await scheduling.BookAsync(request, ct);
        }
        finally
        {
            if (result is not BookingResult.Created)
                limit.Release(who, use);
        }

        switch (result)
        {
            case BookingResult.Created(var appointment, var code):
                if (!notifications.Enqueue(appointment))
                    log.LogWarning("Notification queue is full; {Protocol} was not notified", appointment.Protocol);

                var response = new AppointmentCreatedResponse(
                    appointment.ToResponse(scheduling.CancellableUntil(appointment)),
                    code,
                    $"Keep the access code: it won't be shown again and is required in the {AccessCode.Header} header.");
                return TypedResults.CreatedAtRoute(response, "GetAppointment", new { protocol = appointment.Protocol });

            case BookingResult.Invalid(var errors):
                return TypedResults.ValidationProblem(errors);

            case BookingResult.Unavailable(var reason):
                return TypedResults.Conflict(Problem(StatusCodes.Status409Conflict, "Time slot unavailable", reason));

            default:
                throw new InvalidOperationException("Unknown booking result.");
        }
    }

    private static async Task<Results<Ok<AppointmentResponse>, NotFound<ProblemDetails>>> GetAppointment(
        string protocol, [FromHeader(Name = AccessCode.Header)] string? code,
        SchedulingService scheduling, HttpContext http, CancellationToken ct)
    {
        http.Response.Headers.CacheControl = "no-store";
        var appointment = await scheduling.FindAsync(protocol, code, ct);
        return appointment is null
            ? NotFound("Appointment not found or incorrect access code.")
            : TypedResults.Ok(appointment.ToResponse(scheduling.CancellableUntil(appointment)));
    }

    private static async Task<Results<Ok<AppointmentResponse>, NotFound<ProblemDetails>, UnprocessableEntity<ProblemDetails>>> Cancel(
        string protocol, [FromHeader(Name = AccessCode.Header)] string? code,
        SchedulingService scheduling, HttpContext http, CancellationToken ct)
    {
        http.Response.Headers.CacheControl = "no-store";
        return await scheduling.CancelAsync(protocol, code, ct) switch
        {
            CancellationResult.Cancelled(var a) => TypedResults.Ok(a.ToResponse(scheduling.CancellableUntil(a))),
            CancellationResult.NotAllowed(var reason) =>
                TypedResults.UnprocessableEntity(Problem(StatusCodes.Status422UnprocessableEntity, "Cancellation not allowed", reason)),
            _ => NotFound("Appointment not found or incorrect access code."),
        };
    }

    private static NotFound<ProblemDetails> NotFound(string detail) =>
        TypedResults.NotFound(Problem(StatusCodes.Status404NotFound, "Not found", detail));

    private static ProblemDetails Problem(int status, string title, string detail) =>
        new() { Status = status, Title = title, Detail = detail };
}
