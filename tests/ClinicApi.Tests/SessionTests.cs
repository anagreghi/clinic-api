using System.Net;
using System.Net.Http.Json;
using ClinicApi.Contracts;
using ClinicApi.Dashboard;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace ClinicApi.Tests;

public sealed class SessionTests : IDisposable
{
    private const string Route = "/api/dashboard/appointments";
    private static readonly string AdminPassword = ApiFactory.NewPassword();
    private static readonly string MarinasPassword = ApiFactory.NewPassword();

    private readonly ApiFactory _api = new();
    private readonly WebApplicationFactory<Program> _app;

    public SessionTests() => _app = _api.WithWebHostBuilder(b => b
        .UseSetting("Dashboard:Password", AdminPassword)
        .UseSetting("Dashboard:Passwords:marina", MarinasPassword));

    public void Dispose()
    {
        _app.Dispose();
        _api.Dispose();
    }

    private HttpClient Device() => _app.CreateClient();

    private static async Task<HttpStatusCode> StatusAsync(HttpClient http) => (await http.GetAsync(Route)).StatusCode;

    [Fact]
    public async Task Login_returns_an_opaque_token_and_the_12_hour_limit()
    {
        using var http = Device();
        var login = await http.SignInAsync("admin", AdminPassword);

        Assert.Equal(43, login.Token.Length);
        Assert.DoesNotContain("admin", login.Token);
        Assert.Equal((ApiFactory.Start + SessionStore.AbsoluteTimeout).UtcDateTime, login.ExpiresAtUtc);
        Assert.Null(login.ProfessionalId);
    }

    [Fact]
    public async Task Each_sign_in_gets_a_different_token()
    {
        using var http = Device();
        var first = await http.SignInAsync("admin", AdminPassword);
        var second = await http.SignInAsync("admin", AdminPassword);
        Assert.NotEqual(first.Token, second.Token);
    }

    [Fact]
    public async Task Inactivity_of_15_minutes_ends_the_session_but_use_keeps_it_alive()
    {
        using var http = Device();
        await http.SignInAsync("admin", AdminPassword);

        for (var i = 0; i < 4; i++)
        {
            _api.Clock.Advance(TimeSpan.FromMinutes(14));
            Assert.Equal(HttpStatusCode.OK, await StatusAsync(http));
        }

        _api.Clock.Advance(TimeSpan.FromMinutes(15) + TimeSpan.FromSeconds(1));
        Assert.Equal(HttpStatusCode.Unauthorized, await StatusAsync(http));
        // and it's gone for good: signing in again is the only way back
        Assert.Equal(HttpStatusCode.Unauthorized, await StatusAsync(http));
    }

    [Fact]
    public async Task Session_ends_12_hours_after_sign_in_even_when_in_use()
    {
        using var http = Device();
        await http.SignInAsync("admin", AdminPassword);

        var elapsed = TimeSpan.Zero;
        while (elapsed + TimeSpan.FromMinutes(10) <= SessionStore.AbsoluteTimeout)
        {
            _api.Clock.Advance(TimeSpan.FromMinutes(10));
            elapsed += TimeSpan.FromMinutes(10);
            Assert.Equal(HttpStatusCode.OK, await StatusAsync(http));
        }

        _api.Clock.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal(HttpStatusCode.Unauthorized, await StatusAsync(http));

    }

    [Fact]
    public async Task Reauthenticating_does_not_extend_the_12_hours()
    {
        using var http = Device();
        await http.SignInAsync("admin", AdminPassword);

        for (var elapsed = TimeSpan.Zero; elapsed < SessionStore.AbsoluteTimeout; elapsed += TimeSpan.FromMinutes(10))
        {
            _api.Clock.Advance(TimeSpan.FromMinutes(10));
            Assert.Equal(HttpStatusCode.NoContent, (await http.ReauthenticateAsync(AdminPassword)).StatusCode);
        }

        _api.Clock.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal(HttpStatusCode.Unauthorized, await StatusAsync(http));
    }

    [Fact]
    public async Task Logout_ends_only_this_session()
    {
        using var phone = Device();
        using var laptop = Device();
        await phone.SignInAsync("admin", AdminPassword);
        await laptop.SignInAsync("admin", AdminPassword);

        Assert.Equal(HttpStatusCode.NoContent, (await phone.PostAsync("/api/dashboard/logout", null)).StatusCode);

        Assert.Equal(HttpStatusCode.Unauthorized, await StatusAsync(phone));
        Assert.Equal(HttpStatusCode.Unauthorized, (await phone.PostAsync("/api/dashboard/logout", null)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, await StatusAsync(laptop));
    }

    [Fact]
    public async Task Logout_everywhere_ends_every_session_of_the_user_only()
    {
        using var phone = Device();
        using var laptop = Device();
        using var marina = Device();
        await phone.SignInAsync("admin", AdminPassword);
        await laptop.SignInAsync("admin", AdminPassword);
        await marina.SignInAsync("marina", MarinasPassword);

        Assert.Equal(HttpStatusCode.NoContent, (await laptop.PostAsync("/api/dashboard/logout-all", null)).StatusCode);

        Assert.Equal(HttpStatusCode.Unauthorized, await StatusAsync(phone));
        Assert.Equal(HttpStatusCode.Unauthorized, await StatusAsync(laptop));
        Assert.Equal(HttpStatusCode.OK, await StatusAsync(marina));
    }

    [Fact]
    public async Task Without_a_token_or_with_a_made_up_one_nothing_is_reachable()
    {
        using var http = Device();
        foreach (var token in new string?[] { null, "", "made-up", new string('A', 43), new string('x', 5000) })
        {
            http.UseToken(token);
            Assert.Equal(HttpStatusCode.Unauthorized, await StatusAsync(http));
            Assert.Equal(HttpStatusCode.Unauthorized, (await http.PostAsync("/api/dashboard/logout-all", null)).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await http.GetAsync("/api/dashboard/passkeys")).StatusCode);
        }
    }

    [Fact]
    public async Task Basic_or_other_schemes_are_not_accepted()
    {
        using var http = Device();
        var token = (await http.SignInAsync("admin", AdminPassword)).Token;
        http.DefaultRequestHeaders.Authorization = new("Basic", token);
        Assert.Equal(HttpStatusCode.Unauthorized, await StatusAsync(http));
    }

    [Fact]
    public async Task Successful_and_failed_logins_answer_with_problem_details()
    {
        using var http = Device();
        var response = await http.LoginAsync("admin", "wrong-" + ApiFactory.NewPassword());
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var body = await response.Content.ReadAsStringAsync();
        Assert.Contains("Incorrect username or password.", body);
        Assert.DoesNotContain("token", body, StringComparison.OrdinalIgnoreCase);

        Assert.NotNull(await (await http.LoginAsync("admin", AdminPassword)).Content.ReadFromJsonAsync<LoginResponse>());
    }
}
