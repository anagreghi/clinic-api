using ClinicApi.Contracts;
using ClinicApi.Dashboard;
using ClinicApi.Data;
using ClinicApi.Domain;
using ClinicApi.Scheduling;
using ClinicApi.Security;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace ClinicApi.Endpoints;

/// <summary>Marks a route that needs the user to have proved who they are in the last 10 minutes.</summary>
public sealed class RecentAuthenticationRequired;

/// <summary>
/// Clinic staff routes: each professional sees and changes only their own sessions; the admin sees them all.
/// Everything is denied unless the request carries a valid session token, checked on every request.
/// </summary>
public static class DashboardEndpoints
{
    public const string LoginRateLimit = "dashboard-login";
    public const string PasskeyRateLimit = "dashboard-passkey";

    /// <summary>ProblemDetails type (and <c>code</c>) of a 401 that asks the user to confirm their identity again.</summary>
    public const string ReauthenticationRequired = "reauthentication_required";

    private const string WrongCredentials = "Incorrect username or password.";
    private const string LockedOut =
        "Too many wrong attempts. For safety, password sign-in for this account is paused for 15 minutes. If you have a passkey, you can use it.";
    private const string PasskeysOff = "Passkey sign-in isn't configured on this server yet. Please use your password.";

    public static void MapDashboard(this IEndpointRouteBuilder app)
    {
        var dashboard = app.MapGroup("/api/dashboard").WithTags("Clinic dashboard");

        dashboard.MapPost("/login", SignIn)
            .RequireRateLimiting(LoginRateLimit)
            .WithSummary("Signs in with username and password and returns a session token")
            .WithDescription("The username is `admin` or the professional's id. Send the token to the other dashboard routes: " +
                             "`Authorization: Bearer {token}`. The session ends after 15 minutes without use or 12 hours after " +
                             "signing in. 10 wrong passwords in 15 minutes pause password sign-in for that username for " +
                             "15 minutes (429, the same answer for usernames that don't exist).");

        var passkeySignIn = dashboard.MapGroup("/passkeys/login").RequireRateLimiting(PasskeyRateLimit);

        passkeySignIn.MapPost("/options", SignInOptions)
            .WithSummary("Challenge to sign in with a passkey, without typing the username");

        passkeySignIn.MapPost("", SignInWithPasskey)
            .WithSummary("Signs in with the browser's passkey response and returns a session token");

        var secured = dashboard.MapGroup("").AddEndpointFilter(Authenticate)
            .ProducesProblem(StatusCodes.Status401Unauthorized);

        secured.MapPost("/logout", SignOut)
            .WithSummary("Ends this session");

        secured.MapPost("/logout-all", SignOutEverywhere)
            .WithMetadata(new RecentAuthenticationRequired())
            .WithSummary("Ends all of the user's sessions, on every device, including this one");

        secured.MapPost("/reauthenticate", Reauthenticate)
            .RequireRateLimiting(LoginRateLimit)
            .WithSummary("Confirms the identity with the password before a sensitive action, without a new session");

        secured.MapPost("/passkeys/reauthenticate/options", ReauthenticationOptions)
            .RequireRateLimiting(PasskeyRateLimit)
            .WithSummary("Challenge to confirm the identity with one of the user's passkeys");

        secured.MapPost("/passkeys/reauthenticate", ReauthenticateWithPasskey)
            .RequireRateLimiting(PasskeyRateLimit)
            .WithSummary("Confirms the identity with a passkey before a sensitive action, without a new session");

        secured.MapGet("/passkeys", ListPasskeys)
            .WithSummary("The signed-in user's passkeys");

        secured.MapPost("/passkeys/options", RegistrationOptions)
            .WithMetadata(new RecentAuthenticationRequired())
            .WithSummary("Challenge to register a new passkey");

        secured.MapPost("/passkeys", RegisterPasskey)
            .WithMetadata(new RecentAuthenticationRequired())
            .WithSummary("Registers the passkey created by the browser");

        secured.MapDelete("/passkeys/{id:int}", RemovePasskey)
            .WithMetadata(new RecentAuthenticationRequired())
            .WithSummary("Removes one of the user's own passkeys");

        secured.MapGet("/security-events", ListSecurityEvents)
            .WithSummary("Latest security events and whether the hash chain is intact (admin only)");

        secured.MapGet("/appointments", ListAppointments)
            .WithSummary("Schedule of the whole clinic or of the signed-in professional")
            .WithDescription("Sessions in the period, with the patient's details. Without `from`, starts today; without `to`, runs to the end of the open schedule.");

        secured.MapPost("/appointments/{protocol}/cancel", Cancel)
            .WithMetadata(new RecentAuthenticationRequired())
            .WithSummary("Cancels a session on behalf of the clinic, without the patient's deadline")
            .WithDescription("Another professional's session returns 404, as if it didn't exist. Needs a recent sign-in or reauthentication.");

        secured.MapGet("/time-off", ListTimeOff)
            .WithSummary("Periods without appointments, from today onwards");

        secured.MapPost("/time-off", AddTimeOff)
            .WithSummary("Marks dates and times when the professional is unavailable")
            .WithDescription("The slots disappear from `/api/availability` and can't be booked. The times apply to every day " +
                             "in the period; without them, the whole day is blocked. Sessions already booked are not cancelled.");

        secured.MapDelete("/time-off/{id:int}", RemoveTimeOff)
            .WithMetadata(new RecentAuthenticationRequired())
            .WithSummary("Removes a time-off period and reopens the slots")
            .WithDescription("Needs a recent sign-in or reauthentication.");
    }

    /// <summary>Checks the session on every request; sensitive routes also need a recent authentication.</summary>
    private static async ValueTask<object?> Authenticate(EndpointFilterInvocationContext ctx, EndpointFilterDelegate next)
    {
        var http = ctx.HttpContext;
        var sessions = http.RequestServices.GetRequiredService<SessionStore>();
        const string prefix = "Bearer ";
        string? authorization = http.Request.Headers.Authorization;
        var token = authorization?.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) == true ? authorization[prefix.Length..].Trim() : null;

        // the account may have been disabled since sign-in (password removed or found in a breach)
        if (sessions.Use(token) is not { } current
            || http.RequestServices.GetRequiredService<StaffAccounts>().Find(current.Session.User.Username) is null)
            return TypedResults.Problem("Please sign in again.", statusCode: StatusCodes.Status401Unauthorized);

        if (http.GetEndpoint()?.Metadata.GetMetadata<RecentAuthenticationRequired>() is not null
            && !sessions.IsRecentlyAuthenticated(current.Session))
            return TypedResults.Problem(
                detail: "For your safety, please confirm it's you (password or passkey) before doing this.",
                statusCode: StatusCodes.Status401Unauthorized,
                title: "Please confirm it's you",
                type: ReauthenticationRequired,
                extensions: new Dictionary<string, object?> { ["code"] = ReauthenticationRequired });

        http.Items[typeof(CurrentSession)] = current;
        return await next(ctx);
    }

    private static CurrentSession SessionOf(HttpContext http) => (CurrentSession)http.Items[typeof(CurrentSession)]!;

    private static DashboardUser UserOf(HttpContext http) => SessionOf(http).Session.User;

    // ---- sign-in and sessions ----

    private static async Task<Results<Ok<LoginResponse>, ProblemHttpResult>> SignIn(
        LoginRequest request, DashboardAccess access, SessionStore sessions, SecurityLog log, CancellationToken ct)
    {
        var (result, user) = await access.SignInAsync(request.Username!, request.Password!, ct);
        return result switch
        {
            PasswordCheck.Ok => TypedResults.Ok(await StartSessionAsync(user!, AuthenticationMethod.Password, sessions, log, ct)),
            PasswordCheck.Locked => TypedResults.Problem(LockedOut, statusCode: StatusCodes.Status429TooManyRequests),
            _ => TypedResults.Problem(WrongCredentials, statusCode: StatusCodes.Status401Unauthorized),
        };
    }

    private static async Task<LoginResponse> StartSessionAsync(
        DashboardUser user, AuthenticationMethod method, SessionStore sessions, SecurityLog log, CancellationToken ct)
    {
        var (token, session) = sessions.Create(user, method);
        await log.WriteAsync(SecurityEventTypes.LoginSucceeded, user.Username, method == AuthenticationMethod.Passkey ? "passkey" : "password", ct);
        return new LoginResponse(token, sessions.ExpiresAt(session).UtcDateTime, user.ProfessionalId);
    }

    private static async Task<NoContent> SignOut(HttpContext http, SessionStore sessions, SecurityLog log, CancellationToken ct)
    {
        var current = SessionOf(http);
        sessions.End(current.Key);
        await log.WriteAsync(SecurityEventTypes.Logout, current.Session.User.Username, ct: ct);
        return TypedResults.NoContent();
    }

    private static async Task<NoContent> SignOutEverywhere(HttpContext http, SessionStore sessions, SecurityLog log, CancellationToken ct)
    {
        var user = UserOf(http);
        var ended = sessions.EndAll(user.Username);
        await log.WriteAsync(SecurityEventTypes.LogoutAll, user.Username, $"{ended} session(s) ended", ct);
        return TypedResults.NoContent();
    }

    private static async Task<Results<NoContent, ValidationProblem, ProblemHttpResult>> Reauthenticate(
        ReauthenticateRequest request, DashboardAccess access, SessionStore sessions, SecurityLog log, HttpContext http, CancellationToken ct)
    {
        var current = SessionOf(http);
        switch (await access.ReauthenticateAsync(current.Session.User, request.Password!, ct))
        {
            case PasswordCheck.Wrong:
                return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["password"] = ["Incorrect password."] });
            case PasswordCheck.Locked:
                return TypedResults.Problem(LockedOut, statusCode: StatusCodes.Status429TooManyRequests);
        }
        sessions.MarkAuthenticated(current.Key, AuthenticationMethod.Password);
        await log.WriteAsync(SecurityEventTypes.Reauthenticated, current.Session.User.Username, "password", ct);
        return TypedResults.NoContent();
    }

    // ---- passkeys ----

    private static ProblemHttpResult PasskeysUnavailable() =>
        TypedResults.Problem(PasskeysOff, statusCode: StatusCodes.Status503ServiceUnavailable);

    private static Results<Ok<PasskeyOptionsResponse>, ProblemHttpResult> SignInOptions(PasskeyService passkeys) =>
        passkeys.IsAvailable ? TypedResults.Ok(passkeys.SignInOptions()) : PasskeysUnavailable();

    private static async Task<Results<Ok<LoginResponse>, ProblemHttpResult>> SignInWithPasskey(
        PasskeyAssertionRequest request, PasskeyService passkeys, SessionStore sessions, SecurityLog log, CancellationToken ct)
    {
        if (!passkeys.IsAvailable)
            return PasskeysUnavailable();
        return await passkeys.SignInAsync(request, ct) is { } user
            ? TypedResults.Ok(await StartSessionAsync(user, AuthenticationMethod.Passkey, sessions, log, ct))
            : TypedResults.Problem("We couldn't sign you in with this passkey. Please try again or use your password.",
                statusCode: StatusCodes.Status401Unauthorized);
    }

    private static async Task<Results<Ok<PasskeyOptionsResponse>, ProblemHttpResult>> ReauthenticationOptions(
        PasskeyService passkeys, HttpContext http, CancellationToken ct)
    {
        if (!passkeys.IsAvailable)
            return PasskeysUnavailable();
        return await passkeys.ReauthenticationOptionsAsync(UserOf(http), ct) is { } options
            ? TypedResults.Ok(options)
            : TypedResults.Problem("You don't have a passkey yet. Please confirm with your password.", statusCode: StatusCodes.Status409Conflict);
    }

    private static async Task<Results<NoContent, ProblemHttpResult>> ReauthenticateWithPasskey(
        PasskeyAssertionRequest request, PasskeyService passkeys, SessionStore sessions, SecurityLog log, HttpContext http, CancellationToken ct)
    {
        if (!passkeys.IsAvailable)
            return PasskeysUnavailable();
        var current = SessionOf(http);
        if (!await passkeys.ReauthenticateAsync(current.Session.User, request, ct))
            return TypedResults.Problem("The passkey wasn't confirmed. Please try again or use your password.", statusCode: StatusCodes.Status400BadRequest);
        sessions.MarkAuthenticated(current.Key, AuthenticationMethod.Passkey);
        await log.WriteAsync(SecurityEventTypes.Reauthenticated, current.Session.User.Username, "passkey", ct);
        return TypedResults.NoContent();
    }

    private static async Task<Results<Ok<List<PasskeyResponse>>, ProblemHttpResult>> ListPasskeys(
        PasskeyService passkeys, HttpContext http, CancellationToken ct) =>
        passkeys.IsAvailable ? TypedResults.Ok(await passkeys.ListAsync(UserOf(http), ct)) : PasskeysUnavailable();

    private static async Task<Results<Ok<PasskeyOptionsResponse>, ProblemHttpResult>> RegistrationOptions(
        PasskeyService passkeys, HttpContext http, CancellationToken ct)
    {
        if (!passkeys.IsAvailable)
            return PasskeysUnavailable();
        return await passkeys.RegistrationOptionsAsync(UserOf(http), ct) is { } options
            ? TypedResults.Ok(options)
            : TypedResults.Problem($"You already have {PasskeyService.MaxPerUser} passkeys. Remove one first.", statusCode: StatusCodes.Status409Conflict);
    }

    private static async Task<Results<Created<PasskeyResponse>, ProblemHttpResult>> RegisterPasskey(
        PasskeyRegistrationRequest request, PasskeyService passkeys, HttpContext http, CancellationToken ct)
    {
        if (!passkeys.IsAvailable)
            return PasskeysUnavailable();
        var (created, error) = await passkeys.RegisterAsync(UserOf(http), request, ct);
        return created is not null
            ? TypedResults.Created($"/api/dashboard/passkeys/{created.Id}", created)
            : TypedResults.Problem(error, statusCode: StatusCodes.Status400BadRequest);
    }

    private static async Task<Results<NoContent, NotFound<ProblemDetails>, ProblemHttpResult>> RemovePasskey(
        int id, PasskeyService passkeys, HttpContext http, CancellationToken ct)
    {
        if (!passkeys.IsAvailable)
            return PasskeysUnavailable();
        return await passkeys.RemoveAsync(UserOf(http), id, ct)
            ? TypedResults.NoContent()
            : NotFound("Passkey not found.");
    }

    // ---- security log ----

    private static async Task<Results<Ok<SecurityLogResponse>, ProblemHttpResult>> ListSecurityEvents(
        int? limit, ClinicDbContext db, SecurityLog log, HttpContext http, CancellationToken ct)
    {
        if (!UserOf(http).IsAdmin)
            return TypedResults.Problem("Only the clinic's admin can see the security log.", statusCode: StatusCodes.Status403Forbidden);

        var take = Math.Clamp(limit ?? 100, 1, 500);
        var events = await db.SecurityEvents.AsNoTracking().OrderByDescending(e => e.Sequence).Take(take)
            .Select(e => new SecurityEventResponse(
                e.Sequence, DateTime.SpecifyKind(e.OccurredAtUtc, DateTimeKind.Utc), e.Type, e.Username, e.Ip, e.Detail, e.Hash))
            .ToListAsync(ct);
        var chain = await log.VerifyAsync(ct);
        return TypedResults.Ok(new SecurityLogResponse(chain.Intact, chain.Total, chain.FirstBroken, events));
    }

    // ---- schedule ----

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
        NewTimeOffRequest request, ClinicDbContext db, SchedulingService scheduling, SecurityLog log, HttpContext http, CancellationToken ct)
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
        await log.WriteAsync(SecurityEventTypes.TimeOffCreated, user.Username, $"time off #{timeOff.Id} for {professionalId}", ct);
        return TypedResults.Ok(new TimeOffCreatedResponse(timeOff.ToResponse(), sessions));

        static ValidationProblem Invalid(string field, string error) =>
            TypedResults.ValidationProblem(new Dictionary<string, string[]> { [field] = [error] });
    }

    private static async Task<Results<NoContent, NotFound<ProblemDetails>>> RemoveTimeOff(
        int id, ClinicDbContext db, SecurityLog log, HttpContext http, CancellationToken ct)
    {
        var user = UserOf(http);
        var onlyFor = user.ProfessionalId;
        // the owner check is part of the query: another professional's period returns 404, as if it didn't exist
        var removed = await db.TimeOff
            .Where(t => t.Id == id && (onlyFor == null || t.ProfessionalId == onlyFor))
            .ExecuteDeleteAsync(ct);
        if (removed == 0)
            return NotFound("Time-off period not found.");
        await log.WriteAsync(SecurityEventTypes.TimeOffRemoved, user.Username, $"time off #{id}", ct);
        return TypedResults.NoContent();
    }

    private static async Task<Results<Ok<DashboardAppointmentResponse>, NotFound<ProblemDetails>>> Cancel(
        string protocol, SchedulingService scheduling, SecurityLog log, HttpContext http, CancellationToken ct)
    {
        var user = UserOf(http);
        if (await scheduling.CancelByClinicAsync(protocol, user.ProfessionalId, ct) is not { } appointment)
            return NotFound("Appointment not found.");
        // the protocol identifies the session without any patient details
        await log.WriteAsync(SecurityEventTypes.AppointmentCancelledByClinic, user.Username, appointment.Protocol, ct);
        return TypedResults.Ok(appointment.ToDashboard());
    }

    private static NotFound<ProblemDetails> NotFound(string detail) => TypedResults.NotFound(new ProblemDetails
    {
        Status = StatusCodes.Status404NotFound, Title = "Not found", Detail = detail,
    });
}
