using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ClinicApi.Contracts;
using ClinicApi.Data;
using ClinicApi.Security;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace ClinicApi.Tests;

public sealed class SecurityLogTests : IDisposable
{
    private static readonly string AdminPassword = ApiFactory.NewPassword();
    private static readonly string MarinasPassword = ApiFactory.NewPassword();

    private readonly ApiFactory _api = new();
    private readonly WebApplicationFactory<Program> _app;
    private readonly HttpClient _http;

    public SecurityLogTests()
    {
        _app = _api.WithWebHostBuilder(b => b
            .UseSetting("Dashboard:Password", AdminPassword)
            .UseSetting("Dashboard:Passwords:marina", MarinasPassword));
        _http = _app.CreateClient();
    }

    public void Dispose()
    {
        _app.Dispose();
        _api.Dispose();
    }

    private const string TypedByMistake = "username-typed-by-mistake";

    private async Task<string> GenerateEventsAsync()
    {
        var booking = await _http.PostAsJsonAsync("/api/appointments", new
        {
            serviceId = "individual", professionalId = "marina", start = "2026-12-14T08:00:00", mode = "InPerson",
            name = "Patient Private-Name", email = "private@patient.test", phone = "(43) 98765-4321", privacyConsent = true,
        });
        using var created = JsonDocument.Parse(await booking.Content.ReadAsStringAsync());
        var protocol = created.RootElement.GetProperty("appointment").GetProperty("protocol").GetString()!;

        await _http.LoginAsync("admin", "wrong-" + AdminPassword);
        await _http.LoginAsync(TypedByMistake, AdminPassword);
        await _http.SignInAsync("marina", MarinasPassword);
        var timeOff = await _http.PostAsJsonAsync("/api/dashboard/time-off", new { from = "2026-12-21", to = "2026-12-21" });
        var id = (await timeOff.Content.ReadFromJsonAsync<TimeOffCreatedResponse>())!.TimeOff.Id;
        await _http.DeleteAsync($"/api/dashboard/time-off/{id}");
        await _http.PostAsync($"/api/dashboard/appointments/{protocol}/cancel", null);
        await _http.ReauthenticateAsync(MarinasPassword);
        await _http.PostAsync("/api/dashboard/logout", null);
        await _http.SignInAsync("marina", MarinasPassword);
        await _http.PostAsync("/api/dashboard/logout-all", null);
        return protocol;
    }

    private async Task<T> WithDbAsync<T>(Func<ClinicDbContext, Task<T>> action)
    {
        using var scope = _app.Services.CreateScope();
        return await action(scope.ServiceProvider.GetRequiredService<ClinicDbContext>());
    }

    private async Task<ChainVerification> VerifyAsync()
    {
        using var scope = _app.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<SecurityLog>().VerifyAsync();
    }

    [Fact]
    public async Task Security_events_are_recorded_in_an_intact_chain()
    {
        var protocol = await GenerateEventsAsync();
        var events = await WithDbAsync(db => db.SecurityEvents.OrderBy(e => e.Sequence).ToListAsync());

        Assert.Equal(
            [SecurityEventTypes.LoginFailed, SecurityEventTypes.LoginFailed, SecurityEventTypes.LoginSucceeded,
             SecurityEventTypes.TimeOffCreated, SecurityEventTypes.TimeOffRemoved, SecurityEventTypes.AppointmentCancelledByClinic,
             SecurityEventTypes.Reauthenticated, SecurityEventTypes.Logout, SecurityEventTypes.LoginSucceeded, SecurityEventTypes.LogoutAll],
            events.Select(e => e.Type));
        Assert.Equal("admin", events[0].Username);
        Assert.Null(events[1].Username);
        Assert.Equal(protocol, events[5].Detail);
        Assert.Equal(SecurityLog.GenesisHash, events[0].PreviousHash);
        for (var i = 1; i < events.Count; i++)
            Assert.Equal(events[i - 1].Hash, events[i].PreviousHash);

        var check = await VerifyAsync();
        Assert.True(check.Intact);
        Assert.Equal(events.Count, check.Total);
    }

    [Fact]
    public async Task Log_has_no_password_token_or_patient_details()
    {
        await GenerateEventsAsync();
        var token = (await _http.SignInAsync("admin", AdminPassword)).Token;
        var text = string.Join('\n', await WithDbAsync(db => db.SecurityEvents
            .Select(e => e.Type + "|" + e.Username + "|" + e.Detail + "|" + e.Ip + "|" + e.Hash + "|" + e.PreviousHash).ToListAsync()));

        foreach (var secret in new[] { AdminPassword, MarinasPassword, token, TypedByMistake, "Private-Name", "private@patient.test", "98765-4321" })
            Assert.DoesNotContain(secret, text);
    }

    [Fact]
    public async Task Database_refuses_to_change_or_delete_events()
    {
        await GenerateEventsAsync();
        await Assert.ThrowsAsync<SqliteException>(() => WithDbAsync(db =>
            db.Database.ExecuteSqlRawAsync("UPDATE SecurityEvents SET Type = 'nothing' WHERE Sequence = 1")));
        await Assert.ThrowsAsync<SqliteException>(() => WithDbAsync(db =>
            db.Database.ExecuteSqlRawAsync("DELETE FROM SecurityEvents WHERE Sequence = 2")));
        Assert.True((await VerifyAsync()).Intact);
    }

    [Theory]
    [InlineData("UPDATE SecurityEvents SET Detail = 'tampered' WHERE Sequence = 3", 3)]
    [InlineData("DELETE FROM SecurityEvents WHERE Sequence = 2", 2)]
    [InlineData("UPDATE SecurityEvents SET Username = 'rafael' WHERE Sequence = 7", 7)]
    public async Task Tampering_outside_the_api_is_detected(string tampering, long firstBroken)
    {
        await GenerateEventsAsync();
        // whoever has the database file can drop the triggers; the chain still gives it away
        await WithDbAsync(async db =>
        {
            await db.Database.ExecuteSqlRawAsync("DROP TRIGGER SecurityEvents_NoUpdate");
            await db.Database.ExecuteSqlRawAsync("DROP TRIGGER SecurityEvents_NoDelete");
            return await db.Database.ExecuteSqlRawAsync(tampering);
        });

        var check = await VerifyAsync();
        Assert.False(check.Intact);
        Assert.Equal(firstBroken, check.FirstBroken);

        await _http.SignInAsync("admin", AdminPassword);
        var log = await _http.GetFromJsonAsync<SecurityLogResponse>("/api/dashboard/security-events");
        Assert.False(log!.ChainIntact);
        Assert.Equal(firstBroken, log.FirstBroken);
    }

    [Fact]
    public async Task Broken_chain_is_reported_in_the_log_on_startup()
    {
        await GenerateEventsAsync();
        await WithDbAsync(async db =>
        {
            await db.Database.ExecuteSqlRawAsync("DROP TRIGGER SecurityEvents_NoDelete");
            return await db.Database.ExecuteSqlRawAsync("DELETE FROM SecurityEvents WHERE Sequence = 4");
        });

        // a restart on the same database file
        var logs = new CapturedLogs();
        using var restarted = _api.WithWebHostBuilder(b => b.ConfigureLogging(l => l.AddProvider(logs)));
        using var http = restarted.CreateClient();

        Assert.Contains(logs.Entries, e => e.Level == LogLevel.Error && e.Message.Contains("security log was changed") && e.Message.Contains("event 4"));
    }

    private sealed class CapturedLogs : ILoggerProvider, ILogger
    {
        public List<(LogLevel Level, string Message)> Entries { get; } = [];

        public ILogger CreateLogger(string categoryName) => this;
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Warning;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (IsEnabled(logLevel))
                lock (Entries)
                    Entries.Add((logLevel, formatter(state, exception)));
        }

        public void Dispose() { }
    }

    [Fact]
    public async Task Only_the_admin_sees_the_log()
    {
        await GenerateEventsAsync();

        await _http.SignInAsync("marina", MarinasPassword);
        Assert.Equal(HttpStatusCode.Forbidden, (await _http.GetAsync("/api/dashboard/security-events")).StatusCode);

        _http.UseToken(null);
        Assert.Equal(HttpStatusCode.Unauthorized, (await _http.GetAsync("/api/dashboard/security-events")).StatusCode);

        await _http.SignInAsync("admin", AdminPassword);
        var log = await _http.GetFromJsonAsync<SecurityLogResponse>("/api/dashboard/security-events?limit=3");
        Assert.True(log!.ChainIntact);
        Assert.Equal(3, log.Events.Count);
        Assert.Equal(SecurityEventTypes.LoginSucceeded, log.Events[0].Type); // newest first
        Assert.True(log.Total > 3);
    }

    [Fact]
    public async Task Lockout_and_passkey_events_are_recorded()
    {
        for (var i = 0; i < 10; i++)
            await _http.LoginAsync("admin", "wrong");
        var types = await WithDbAsync(db => db.SecurityEvents.Select(e => e.Type).ToListAsync());
        Assert.Equal(10, types.Count(t => t == SecurityEventTypes.LoginFailed));
        Assert.Single(types, SecurityEventTypes.Lockout);

        using var authenticator = new SoftwareAuthenticator();
        await _http.SignInAsync("marina", MarinasPassword);
        var options = (await (await _http.PostAsync("/api/dashboard/passkeys/options", null)).Content.ReadFromJsonAsync<PasskeyOptionsResponse>())!;
        var created = await _http.PostAsJsonAsync("/api/dashboard/passkeys",
            new PasskeyRegistrationRequest { Id = options.Id, Name = "phone", Response = authenticator.Create(options.Options) });
        var passkey = (await created.Content.ReadFromJsonAsync<PasskeyResponse>())!;
        var login = (await (await _http.PostAsync("/api/dashboard/passkeys/login/options", null)).Content.ReadFromJsonAsync<PasskeyOptionsResponse>())!;
        await _http.PostAsJsonAsync("/api/dashboard/passkeys/login", new PasskeyAssertionRequest { Id = login.Id, Response = authenticator.Get(login.Options) });
        await _http.DeleteAsync($"/api/dashboard/passkeys/{passkey.Id}");

        var last = await WithDbAsync(db => db.SecurityEvents.OrderBy(e => e.Sequence).Select(e => e.Type).ToListAsync());
        Assert.Equal([SecurityEventTypes.LoginSucceeded, SecurityEventTypes.PasskeyRegistered, SecurityEventTypes.PasskeyUsed,
            SecurityEventTypes.LoginSucceeded, SecurityEventTypes.PasskeyRemoved], last[^5..]);
        Assert.True((await VerifyAsync()).Intact);
    }
}
