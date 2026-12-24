using System.Text.Json.Serialization;
using System.Threading.RateLimiting;
using ClinicApi.Dashboard;
using ClinicApi.Data;
using ClinicApi.Endpoints;
using ClinicApi.Notifications;
using ClinicApi.Protection;
using ClinicApi.Scheduling;
using ClinicApi.Security;
using Microsoft.EntityFrameworkCore;
using Scalar.AspNetCore;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddOptions<SchedulingOptions>()
    .Bind(builder.Configuration.GetSection("Scheduling"))
    .ValidateDataAnnotations()
    .ValidateOnStart();

builder.Services.AddDbContext<ClinicDbContext>(o =>
    o.UseSqlite(builder.Configuration.GetConnectionString("Clinic")));
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddScoped<SchedulingService>();
builder.Services.AddSingleton<Visitor>();
builder.Services.AddSingleton<BookingLimit>();

// staff access: accounts checked on startup, in-memory sessions and lockout, passkeys and the security log
builder.Services.AddHttpContextAccessor();
builder.Services.AddMemoryCache(o => o.SizeLimit = 10_000); // passkey challenges (each entry counts as 1)
builder.Services.AddHttpClient<IPwnedPasswordChecker, HaveIBeenPwnedChecker>(c =>
{
    c.BaseAddress = HaveIBeenPwnedChecker.BaseAddress;
    c.Timeout = HaveIBeenPwnedChecker.Timeout;
    c.DefaultRequestHeaders.UserAgent.ParseAdd("clinic-api-password-check");
});
builder.Services.AddSingleton<StaffAccounts>();
builder.Services.AddSingleton<LoginProtection>();
builder.Services.AddSingleton<SessionStore>();
builder.Services.AddSingleton(sp => new Fido2Provider(
    sp.GetRequiredService<IConfiguration>().GetSection("Passkeys").Get<PasskeyOptions>() ?? new PasskeyOptions(),
    sp.GetRequiredService<IHostEnvironment>().IsDevelopment()));
builder.Services.AddScoped<SecurityLog>();
builder.Services.AddScoped<DashboardAccess>();
builder.Services.AddScoped<PasskeyService>();

builder.Services.Configure<NotificationOptions>(builder.Configuration.GetSection("Notifications"));
builder.Services.AddHttpClient(NotificationSender.ClientName, c => c.Timeout = TimeSpan.FromSeconds(15));
builder.Services.AddSingleton<NotificationQueue>();
builder.Services.AddHostedService<NotificationSender>();

builder.Services.AddValidation();
builder.Services.AddProblemDetails();
builder.Services.ConfigureHttpJsonOptions(o =>
    // names only: a number outside the list would slip past the business rules
    o.SerializerOptions.Converters.Add(new JsonStringEnumConverter(allowIntegerValues: false)));

builder.Services.AddOpenApi(o => o.AddDocumentTransformer((doc, _, _) =>
{
    doc.Info.Title = "Acolher · Booking API";
    doc.Info.Version = "v1";
    doc.Info.Description =
        "Booking API for Acolher, a fictional psychology clinic in Brazil (portfolio project). " +
        "All times are the clinic's local time (America/Sao_Paulo).";
    return Task.CompletedTask;
}));

builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    o.AddPolicy(ClinicEndpoints.BookingRateLimit, ctx => RateLimitPartition.GetFixedWindowLimiter(
        VisitorKey(ctx),
        _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = builder.Configuration.GetValue("Scheduling:BookingsPerMinute", 5),
            Window = TimeSpan.FromMinutes(1),
        }));
    // makes guessing staff passwords harder; on top of this per-IP limit, each account locks after 10 wrong passwords
    o.AddPolicy(DashboardEndpoints.LoginRateLimit, ctx => RateLimitPartition.GetFixedWindowLimiter(
        VisitorKey(ctx),
        _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = builder.Configuration.GetValue("Dashboard:LoginsPerMinute", 5),
            Window = TimeSpan.FromMinutes(1),
        }));
    // passkey challenges and answers (a sign-in takes two requests)
    o.AddPolicy(DashboardEndpoints.PasskeyRateLimit, ctx => RateLimitPartition.GetFixedWindowLimiter(
        VisitorKey(ctx),
        _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = builder.Configuration.GetValue("Dashboard:PasskeyRequestsPerMinute", 20),
            Window = TimeSpan.FromMinutes(1),
        }));

    // the same visitor key as the daily booking limit: one IPv4 address or one IPv6 /64 network
    static string VisitorKey(HttpContext ctx) => ctx.RequestServices.GetRequiredService<Visitor>().KeyFor(ctx);
});

var origins = builder.Configuration.GetSection("Cors:Origins").Get<string[]>() ?? [];
builder.Services.AddCors(o => o.AddDefaultPolicy(p => p
    .WithOrigins(origins)
    .WithHeaders("Content-Type", "Authorization", AccessCode.Header)
    .WithMethods("GET", "POST", "DELETE")));

builder.Services.AddHealthChecks().AddDbContextCheck<ClinicDbContext>();

var app = builder.Build();

// creates/updates the database on startup (local SQLite; in a real production setup this would be a deploy step)
using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
    if (db.Database.IsRelational())
        await db.Database.MigrateAsync();

    var chain = await scope.ServiceProvider.GetRequiredService<SecurityLog>().VerifyAsync();
    if (!chain.Intact)
        app.Logger.LogError("The security log was changed or has a gap from event {Sequence} onwards.", chain.FirstBroken);
}

// short, missing or breached passwords leave their accounts disabled (warnings in the log, never the password)
await app.Services.GetRequiredService<StaffAccounts>().LoadAsync();
if (app.Services.GetRequiredService<Fido2Provider>().Fido is null)
    app.Logger.LogWarning("Passkeys are off: set Passkeys__RpId and Passkeys__Origins__0 to turn them on.");

app.UseSecurityHeaders();
app.UseExceptionHandler();
app.UseStatusCodePages();
app.UseCors();
app.UseRateLimiter();

app.MapOpenApi();
app.MapScalarApiReference("/docs", o => o
    .WithTitle("Acolher · Booking API")
    .WithDefaultHttpClient(ScalarTarget.Shell, ScalarClient.Curl)
    // public portfolio page: no developer toolbar/ads, AI assistant or telemetry
    .HideDeveloperTools()
    .DisableAgent()
    .DisableMcp()
    .DisableTelemetry());
app.MapGet("/", () => Results.Redirect("/docs")).ExcludeFromDescription();
app.MapHealthChecks("/health");

app.MapClinic();
app.MapDashboard();

app.Run();

public partial class Program;
