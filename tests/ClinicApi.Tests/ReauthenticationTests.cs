using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ClinicApi.Contracts;
using ClinicApi.Dashboard;
using ClinicApi.Endpoints;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace ClinicApi.Tests;

public sealed class ReauthenticationTests : IDisposable
{
    private static readonly string Password = ApiFactory.NewPassword();

    private readonly ApiFactory _api = new();
    private readonly WebApplicationFactory<Program> _app;
    private readonly HttpClient _http;

    public ReauthenticationTests()
    {
        _app = _api.WithWebHostBuilder(b => b.UseSetting("Dashboard:Password", Password));
        _http = _app.CreateClient();
    }

    public void Dispose()
    {
        _app.Dispose();
        _api.Dispose();
    }

    /// <summary>Every route that needs a recent sign-in or reauthentication (10 minutes).</summary>
    public static TheoryData<string, string> SensitiveRoutes => new()
    {
        { "POST", "/api/dashboard/appointments/ACL-261214-AAAA/cancel" },
        { "DELETE", "/api/dashboard/time-off/1" },
        { "POST", "/api/dashboard/passkeys/options" },
        { "POST", "/api/dashboard/passkeys" },
        { "DELETE", "/api/dashboard/passkeys/1" },
        { "POST", "/api/dashboard/logout-all" },
    };

    private Task<HttpResponseMessage> SendAsync(string method, string route) =>
        _http.SendAsync(new HttpRequestMessage(new HttpMethod(method), route)
        {
            Content = method == "POST" ? JsonContent.Create(new { id = "x", name = "x", response = "{}" }) : null,
        });

    [Theory]
    [MemberData(nameof(SensitiveRoutes))]
    public async Task Sensitive_route_asks_to_confirm_the_identity_after_10_minutes(string method, string route)
    {
        await _http.SignInAsync("admin", Password);
        _api.Clock.Advance(SessionStore.RecentAuthentication + TimeSpan.FromSeconds(1));

        var response = await SendAsync(method, route);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(DashboardEndpoints.ReauthenticationRequired, problem.RootElement.GetProperty("type").GetString());
        Assert.Equal(DashboardEndpoints.ReauthenticationRequired, problem.RootElement.GetProperty("code").GetString());

        // the session itself is still valid: reading works, and nothing was done
        Assert.Equal(HttpStatusCode.OK, (await _http.GetAsync("/api/dashboard/appointments")).StatusCode);

        Assert.Equal(HttpStatusCode.NoContent, (await _http.ReauthenticateAsync(Password)).StatusCode);
        var retried = await SendAsync(method, route);
        Assert.NotEqual(HttpStatusCode.Unauthorized, retried.StatusCode);
    }

    [Fact]
    public async Task Right_after_sign_in_no_confirmation_is_needed()
    {
        await _http.SignInAsync("admin", Password);
        _api.Clock.Advance(SessionStore.RecentAuthentication);
        Assert.Equal(HttpStatusCode.NoContent, (await _http.PostAsync("/api/dashboard/logout-all", null)).StatusCode);
    }

    [Fact]
    public async Task Reading_and_adding_time_off_do_not_need_a_confirmation()
    {
        await _http.SignInAsync("admin", Password);
        _api.Clock.Advance(TimeSpan.FromMinutes(14));
        Assert.Equal(HttpStatusCode.OK, (await _http.GetAsync("/api/dashboard/time-off")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await _http.GetAsync("/api/dashboard/passkeys")).StatusCode);
        var added = await _http.PostAsJsonAsync("/api/dashboard/time-off",
            new { professionalId = "marina", from = "2026-12-21", to = "2026-12-21" });
        Assert.Equal(HttpStatusCode.OK, added.StatusCode);
    }

    [Fact]
    public async Task Reauthentication_keeps_the_same_session_and_token()
    {
        var token = (await _http.SignInAsync("admin", Password)).Token;
        var sessions = _app.Services.GetRequiredService<SessionStore>();
        Assert.Equal(1, sessions.Count("admin"));

        _api.Clock.Advance(TimeSpan.FromMinutes(12));
        var response = await _http.ReauthenticateAsync(Password);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal(0, response.Content.Headers.ContentLength ?? 0);
        Assert.Equal(1, sessions.Count("admin"));
        Assert.Equal($"Bearer {token}", _http.DefaultRequestHeaders.Authorization!.ToString());
        Assert.Equal(HttpStatusCode.NoContent, (await _http.PostAsync("/api/dashboard/logout-all", null)).StatusCode);
    }

    [Fact]
    public async Task Wrong_password_does_not_confirm_the_identity()
    {
        await _http.SignInAsync("admin", Password);
        _api.Clock.Advance(TimeSpan.FromMinutes(11));

        var wrong = await _http.ReauthenticateAsync("wrong-" + Password);
        Assert.Equal(HttpStatusCode.BadRequest, wrong.StatusCode);
        Assert.Contains("Incorrect password.", await wrong.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.Unauthorized, (await _http.PostAsync("/api/dashboard/logout-all", null)).StatusCode);
    }

    [Fact]
    public async Task Reauthentication_needs_a_session()
    {
        Assert.Equal(HttpStatusCode.Unauthorized, (await _http.ReauthenticateAsync(Password)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await _http.PostAsJsonAsync("/api/dashboard/passkeys/reauthenticate", new PasskeyAssertionRequest { Id = "x", Response = "{}" })).StatusCode);
    }
}
