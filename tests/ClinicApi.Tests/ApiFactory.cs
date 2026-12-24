using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using ClinicApi.Contracts;
using ClinicApi.Data;
using ClinicApi.Security;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Time.Testing;

namespace ClinicApi.Tests;

/// <summary>Runs the API in memory with an isolated SQLite database and a controlled clock.</summary>
public sealed class ApiFactory : WebApplicationFactory<Program>
{
    // Thursday, 10 Dec 2026, 9 AM in Brasília (UTC-3)
    public static readonly DateTimeOffset Start = new(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);

    /// <summary>The same passkey settings as production (render.yaml).</summary>
    public const string RpId = "anagreghi.github.io";
    public const string Origin = "https://anagreghi.github.io";

    // one file per test: each request opens its own connection, as in production
    // (a shared SqliteConnection doesn't support concurrent requests)
    private readonly string _file = Path.Combine(Path.GetTempPath(), $"clinic-test-{Guid.NewGuid():N}.db");

    public FakeTimeProvider Clock { get; } = new(Start);

    /// <summary>Replaces the Have I Been Pwned lookup: tests never go out to the internet.</summary>
    public PwnedPasswordsStub Pwned { get; } = new();

    /// <summary>A random password generated for this test run (never a real one), long enough for the policy.</summary>
    public static string NewPassword() => "test-" + RandomNumberGenerator.GetHexString(24, lowercase: true);

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("Scheduling:BookingsPerMinute", "1000");
        builder.UseSetting("Scheduling:BookingsPerDay", "1000");
        builder.UseSetting("Dashboard:LoginsPerMinute", "1000");
        builder.UseSetting("Dashboard:PasskeyRequestsPerMinute", "1000");
        builder.UseSetting("Passkeys:RpId", RpId);
        builder.UseSetting("Passkeys:Origins:0", Origin);
        builder.ConfigureServices(services =>
        {
            services.RemoveAll<DbContextOptions<ClinicDbContext>>();
            services.RemoveAll<IDbContextOptionsConfiguration<ClinicDbContext>>();
            services.AddDbContext<ClinicDbContext>(o => o.UseSqlite($"Data Source={_file};Pooling=False"));
            services.RemoveAll<TimeProvider>();
            services.AddSingleton<TimeProvider>(Clock);
            services.RemoveAll<IPwnedPasswordChecker>();
            services.AddSingleton<IPwnedPasswordChecker>(Pwned);
        });
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        foreach (var suffix in new[] { "", "-wal", "-shm" })
            File.Delete(_file + suffix);
    }
}

/// <summary>"Breached" passwords for the tests; nothing is sent anywhere.</summary>
public sealed class PwnedPasswordsStub : IPwnedPasswordChecker
{
    public HashSet<string> Breached { get; } = [];
    public List<string> Checked { get; } = [];

    public Task<bool> IsPwnedAsync(string password, CancellationToken ct)
    {
        lock (Checked)
            Checked.Add(password);
        return Task.FromResult(Breached.Contains(password));
    }
}

internal static class StaffClient
{
    public const string Login = "/api/dashboard/login";

    public static Task<HttpResponseMessage> LoginAsync(this HttpClient http, string username, string password) =>
        http.PostAsJsonAsync(Login, new { username, password });

    /// <summary>Signs in and keeps the token in the client, like the website keeps it in memory.</summary>
    public static async Task<LoginResponse> SignInAsync(this HttpClient http, string username, string password)
    {
        var response = await http.LoginAsync(username, password);
        response.EnsureSuccessStatusCode();
        var login = (await response.Content.ReadFromJsonAsync<LoginResponse>())!;
        http.UseToken(login.Token);
        return login;
    }

    public static void UseToken(this HttpClient http, string? token) =>
        http.DefaultRequestHeaders.Authorization = token is null ? null : new AuthenticationHeaderValue("Bearer", token);

    public static Task<HttpResponseMessage> ReauthenticateAsync(this HttpClient http, string password) =>
        http.PostAsJsonAsync("/api/dashboard/reauthenticate", new { password });
}
