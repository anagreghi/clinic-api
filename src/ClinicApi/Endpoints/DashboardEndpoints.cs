using ClinicApi.Contracts;
using ClinicApi.Dashboard;
using ClinicApi.Data;
using ClinicApi.Domain;
using ClinicApi.Protection;
using ClinicApi.Scheduling;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace ClinicApi.Endpoints;

/// <summary>Clinic staff routes: each professional sees and cancels only their own sessions; the admin sees them all.</summary>
public static class DashboardEndpoints
{
    public const string LoginRateLimit = "dashboard-login";

    public static void MapDashboard(this IEndpointRouteBuilder app)
    {
        var dashboard = app.MapGroup("/api/dashboard").WithTags("Clinic dashboard");

        dashboard.MapPost("/login", SignIn)
            .RequireRateLimiting(LoginRateLimit)
            .WithSummary("Exchanges username and password for a token")
            .WithDescription("The username is `admin` or the professional's id. Send the token to the other dashboard routes: `Authorization: Bearer {token}`. Valid for 8 hours.");

        var secured = dashboard.MapGroup("").AddEndpointFilter(async (ctx, next) =>
        {
            var access = ctx.HttpContext.RequestServices.GetRequiredService<DashboardAccess>();
            if (access.Validate(ctx.HttpContext.Request.Headers.Authorization) is { } user)
            {
                ctx.HttpContext.Items[typeof(DashboardUser)] = user;
                return await next(ctx);
            }
            return TypedResults.Problem("Please sign in with your username and password.", statusCode: StatusCodes.Status401Unauthorized);
        }).ProducesProblem(StatusCodes.Status401Unauthorized);

        secured.MapGet("/appointments", ListAppointments)
            .WithSummary("Schedule of the whole clinic or of the signed-in professional")
            .WithDescription("Sessions in the period, with the patient's details. Without `from`, starts today; without `to`, runs to the end of the open schedule.");

        secured.MapPost("/appointments/{protocol}/cancel", Cancel)
            .WithSummary("Cancels a session on behalf of the clinic, without the patient's deadline")
            .WithDescription("Another professional's session returns 404, as if it didn't exist.");

        secured.MapGet("/time-off", ListTimeOff)
            .WithSummary("Periods without appointments, from today onwards");

        secured.MapPost("/time-off", AddTimeOff)
            .WithSummary("Marks dates and times when the professional is unavailable")
            .WithDescription("The slots disappear from `/api/availability` and can't be booked. The times apply to every day " +
                             "in the period; without them, the whole day is blocked. Sessions already booked are not cancelled.");

        secured.MapDelete("/time-off/{id:int}", RemoveTimeOff)
            .WithSummary("Removes a time-off period and reopens the slots");
    }

    private static DashboardUser UserOf(HttpContext http) => (DashboardUser)http.Items[typeof(DashboardUser)]!;

    private static Results<Ok<LoginResponse>, ProblemHttpResult> SignIn(
        LoginRequest request, DashboardAccess access, LoginProtection protection, Visitor visitor, HttpContext http)
    {
        http.Response.Headers.CacheControl = "no-store";
        var (blocked, login) = protection.Try(request.Username, visitor.KeyFor(http),
            () => access.SignIn(request.Username, request.Password));
        if (blocked)
            return TypedResults.Problem("Too many attempts. Please wait a few minutes.", statusCode: StatusCodes.Status429TooManyRequests);

        return login is var (token, expires, user)
            ? TypedResults.Ok(new LoginResponse(token, expires, user.ProfessionalId))
            : TypedResults.Problem("Incorrect username or password.", statusCode: StatusCodes.Status401Unauthorized);
    }

    private static async Task<Ok<List<DashboardAppointmentResponse>>> ListAppointments(
        DateOnly? from, DateOnly? to, string? professionalId,
        ClinicDbContext db, SchedulingService scheduling, HttpContext http, CancellationToken ct)
    {
        http.Response.Headers.CacheControl = "no-store"; // personal data

        var onlyFor = UserOf(http).ProfessionalId;
        var start = (from ?? DateOnly.FromDateTime(scheduling.LocalNow)).ToDateTime(TimeOnly.MinValue);
        var query = db.Appointments.AsNoTracking()
            .Include(a => a.Service)
            .Include(a => a.Professional)
            .Where(a => a.Start >= start)
            .Where(a => onlyFor == null || a.ProfessionalId == onlyFor)
            .Where(a => professionalId == null || a.ProfessionalId == professionalId);
        if (to is { } last && last < DateOnly.MaxValue)
        {
            var end = last.AddDays(1).ToDateTime(TimeOnly.MinValue);
            query = query.Where(a => a.Start < end);
        }

        var sessions = await query.OrderBy(a => a.Start).ThenBy(a => a.ProfessionalId).ToListAsync(ct);
        return TypedResults.Ok(sessions.Select(a => a.ToDashboard()).ToList());
    }

    private static async Task<Ok<List<TimeOffResponse>>> ListTimeOff(
        ClinicDbContext db, SchedulingService scheduling, HttpContext http, CancellationToken ct)
    {
        http.Response.Headers.CacheControl = "no-store";
        var onlyFor = UserOf(http).ProfessionalId;
        var today = DateOnly.FromDateTime(scheduling.LocalNow);
        var periods = await db.TimeOff.AsNoTracking()
            .Where(t => t.To >= today && (onlyFor == null || t.ProfessionalId == onlyFor))
            .OrderBy(t => t.From).ThenBy(t => t.StartTime).ThenBy(t => t.Id)
            .ToListAsync(ct);
        return TypedResults.Ok(periods.Select(t => t.ToResponse()).ToList());
    }

    private static async Task<Results<Ok<TimeOffCreatedResponse>, ValidationProblem>> AddTimeOff(
        NewTimeOffRequest request, ClinicDbContext db, SchedulingService scheduling, HttpContext http, CancellationToken ct)
    {
        var user = UserOf(http);
        var professionalId = request.ProfessionalId ?? user.ProfessionalId;
        if (!user.IsAdmin && professionalId != user.ProfessionalId)
            return Invalid("professionalId", "You can only block your own schedule.");
        if (professionalId is null || !await db.Professionals.AnyAsync(p => p.Id == professionalId, ct))
            return Invalid("professionalId", "Please choose the professional.");
        if (request.To < DateOnly.FromDateTime(scheduling.LocalNow))
            return Invalid("to", "This period is already in the past.");

        var (timeOff, sessions) = await scheduling.AddTimeOffAsync(new TimeOff
        {
            ProfessionalId = professionalId, From = request.From!.Value, To = request.To!.Value,
            StartTime = request.StartTime, EndTime = request.EndTime,
        }, ct);
        return TypedResults.Ok(new TimeOffCreatedResponse(timeOff.ToResponse(), sessions));

        static ValidationProblem Invalid(string field, string error) =>
            TypedResults.ValidationProblem(new Dictionary<string, string[]> { [field] = [error] });
    }

    private static async Task<Results<NoContent, NotFound<ProblemDetails>>> RemoveTimeOff(
        int id, ClinicDbContext db, HttpContext http, CancellationToken ct)
    {
        var onlyFor = UserOf(http).ProfessionalId;
        var removed = await db.TimeOff
            .Where(t => t.Id == id && (onlyFor == null || t.ProfessionalId == onlyFor))
            .ExecuteDeleteAsync(ct);
        return removed > 0
            ? TypedResults.NoContent()
            : TypedResults.NotFound(new ProblemDetails
            {
                Status = StatusCodes.Status404NotFound, Title = "Not found", Detail = "Time-off period not found.",
            });
    }

    private static async Task<Results<Ok<DashboardAppointmentResponse>, NotFound<ProblemDetails>>> Cancel(
        string protocol, SchedulingService scheduling, HttpContext http, CancellationToken ct) =>
        await scheduling.CancelByClinicAsync(protocol, UserOf(http).ProfessionalId, ct) is { } appointment
            ? TypedResults.Ok(appointment.ToDashboard())
            : TypedResults.NotFound(new ProblemDetails
            {
                Status = StatusCodes.Status404NotFound, Title = "Not found", Detail = "Appointment not found.",
            });
}
