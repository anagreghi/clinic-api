using System.Text.Json.Serialization;
using System.Threading.RateLimiting;
using ClinicApi.Dashboard;
using ClinicApi.Data;
using ClinicApi.Endpoints;
using ClinicApi.Notifications;
using ClinicApi.Scheduling;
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
builder.Services.AddDataProtection();
builder.Services.AddSingleton<DashboardAccess>();

builder.Services.Configure<NotificationOptions>(builder.Configuration.GetSection("Notifications"));
builder.Services.AddHttpClient(NotificationSender.ClientName, c => c.Timeout = TimeSpan.FromSeconds(15));
builder.Services.AddSingleton<NotificationQueue>();
builder.Services.AddHostedService<NotificationSender>();

builder.Services.AddValidation();
builder.Services.AddProblemDetails();
builder.Services.ConfigureHttpJsonOptions(o =>
    o.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));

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
        ClientIp(ctx),
        _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = builder.Configuration.GetValue("Scheduling:BookingsPerMinute", 5),
            Window = TimeSpan.FromMinutes(1),
        }));
    // makes guessing staff passwords harder
    o.AddPolicy(DashboardEndpoints.LoginRateLimit, ctx => RateLimitPartition.GetFixedWindowLimiter(
        ClientIp(ctx),
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 5, Window = TimeSpan.FromMinutes(1) }));

    // behind a proxy every request arrives with the proxy's IP; Proxy:IpHeader names the header carrying the client's IP.
    // Only configure a header that the proxy itself overwrites, otherwise clients can forge it.
    string ClientIp(HttpContext ctx) =>
        builder.Configuration["Proxy:IpHeader"] is { Length: > 0 } header && ctx.Request.Headers[header].FirstOrDefault() is { Length: > 0 } ip
            ? ip
            : ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown";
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
}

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
