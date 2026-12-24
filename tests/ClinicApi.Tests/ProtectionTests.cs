using System.Net;
using System.Net.Http.Json;
using ClinicApi.Scheduling;
using ClinicApi.Protection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Time.Testing;

namespace ClinicApi.Tests;

public sealed class ProtectionTests : IDisposable
{
    private const string Ip = "X-Test-Ip";
    // generated per run and long enough for the password policy (15+ characters)
    private readonly string _password = ApiFactory.NewPassword();
    private readonly ApiFactory _api = new();
    private readonly HttpClient _http;

    public ProtectionTests() => _http = _api.WithWebHostBuilder(b => b
        .UseSetting("Proxy:IpHeader", Ip)
        .UseSetting("Scheduling:BookingsPerDay", "2")
        .UseSetting("Dashboard:Password", _password)).CreateClient();

    public void Dispose() => _api.Dispose();

    private Task<HttpResponseMessage> SendAsync(string route, object body, string ip)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, route) { Content = JsonContent.Create(body) };
        request.Headers.Add(Ip, ip);
        return _http.SendAsync(request);
    }

    private Task<HttpResponseMessage> BookAsync(string start, string ip = "203.0.113.1", object? mode = null,
        string service = "individual", string professional = "marina") => SendAsync("/api/appointments", new
    {
        serviceId = service, professionalId = professional, start, mode = mode ?? "InPerson",
        name = "Test Patient", email = "p@test.com", phone = "(43) 99999-9999", privacyConsent = true,
    }, ip);

    private async Task<HttpStatusCode> SignInAsync(string password, string ip) =>
        (await SendAsync("/api/dashboard/login", new { username = "admin", password }, ip)).StatusCode;

    [Fact]
    public async Task Limits_daily_bookings_from_the_same_visitor()
    {
        Assert.Equal(HttpStatusCode.Created, (await BookAsync("2026-12-14T08:00:00")).StatusCode);
        // a taken slot doesn't use up the limit
        Assert.Equal(HttpStatusCode.Conflict, (await BookAsync("2026-12-14T08:00:00")).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await BookAsync("2026-12-14T09:00:00")).StatusCode);

        Assert.Equal(HttpStatusCode.TooManyRequests, (await BookAsync("2026-12-14T10:00:00")).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await BookAsync("2026-12-14T10:00:00", "203.0.113.2")).StatusCode);

        _api.Clock.Advance(TimeSpan.FromDays(1));
        Assert.Equal(HttpStatusCode.Created, (await BookAsync("2026-12-14T11:00:00")).StatusCode);
    }

    [Fact]
    public async Task Wrong_passwords_from_many_addresses_add_up_for_the_same_user()
    {
        Assert.Equal(HttpStatusCode.OK, await SignInAsync(_password, "198.51.100.1"));

        for (var i = 1; i < LoginProtection.MaxFailures; i++)
            Assert.Equal(HttpStatusCode.Unauthorized, await SignInAsync("wrong", $"203.0.113.{i}"));
        Assert.Equal(HttpStatusCode.TooManyRequests, await SignInAsync("wrong", "203.0.113.10"));

        // while locked, not even the right password is evaluated, from any network:
        // the staff can still get in with a passkey (see PasskeyTests)
        Assert.Equal(HttpStatusCode.TooManyRequests, await SignInAsync(_password, "203.0.113.99"));
        Assert.Equal(HttpStatusCode.TooManyRequests, await SignInAsync(_password, "198.51.100.1"));

        _api.Clock.Advance(LoginProtection.Duration);
        Assert.Equal(HttpStatusCode.OK, await SignInAsync(_password, "203.0.113.99"));
    }

    [Fact]
    public async Task Simultaneous_wrong_passwords_never_get_past_the_limit()
    {
        var protection = new LoginProtection(new FakeTimeProvider());
        var outcomes = await Task.WhenAll(Enumerable.Range(0, 50).Select(_ =>
            Task.Run(() => protection.Try<string>("admin", () => null).Outcome)));

        Assert.Equal(LoginProtection.MaxFailures, outcomes.Count(o => o is LoginOutcome.Failed or LoginOutcome.LockedNow));
        Assert.Equal(1, outcomes.Count(o => o == LoginOutcome.LockedNow));
        Assert.Equal(LoginOutcome.Locked, protection.Try("Admin ", () => "right").Outcome);
    }

    [Fact]
    public async Task Forged_ip_header_values_are_ignored()
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/dashboard/login")
        {
            Content = JsonContent.Create(new { username = "admin", password = _password }),
        };
        request.Headers.Add(Ip, "not-an-address; DROP TABLE");
        Assert.Equal(HttpStatusCode.OK, (await _http.SendAsync(request)).StatusCode);

        var visitor = new Visitor(new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Proxy:IpHeader"] = Ip }).Build());
        var ctx = new DefaultHttpContext();
        ctx.Request.Headers[Ip] = "not-an-address";
        ctx.Connection.RemoteIpAddress = IPAddress.Parse("192.0.2.5");
        Assert.Equal("192.0.2.5", visitor.KeyFor(ctx));

        ctx.Request.Headers[Ip] = "2001:db8::7";
        Assert.Equal("2001:db8::7", visitor.AddressOf(ctx)!.ToString());
    }

    [Theory]
    [InlineData("9999-12-31")]
    [InlineData("0001-01-01")]
    public async Task Dates_outside_the_schedule_dont_cause_an_internal_error(string date)
    {
        var free = await _http.GetAsync($"/api/availability?serviceId=individual&date={date}");
        Assert.Equal(HttpStatusCode.OK, free.StatusCode);
        Assert.Contains("\"days\":[]", await free.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.Conflict, (await BookAsync($"{date}T23:30:00")).StatusCode);
    }

    [Fact]
    public async Task Dashboard_accepts_the_last_calendar_date_and_rejects_time_off_on_it()
    {
        var login = await (await SendAsync("/api/dashboard/login", new { username = "admin", password = _password }, "198.51.100.1"))
            .Content.ReadFromJsonAsync<Contracts.LoginResponse>();
        _http.DefaultRequestHeaders.Authorization = new("Bearer", login!.Token);

        Assert.Equal(HttpStatusCode.OK, (await _http.GetAsync("/api/dashboard/appointments?to=9999-12-31")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await _http.PostAsJsonAsync("/api/dashboard/time-off",
            new { professionalId = "marina", from = "9999-12-31", to = "9999-12-31" })).StatusCode);
    }

    [Theory]
    [InlineData(99)]
    [InlineData(1)]
    public async Task Numeric_mode_is_rejected(int mode) =>
        Assert.Equal(HttpStatusCode.BadRequest,
            (await BookAsync("2026-12-14T08:00:00", mode: mode, service: "child", professional: "beatriz")).StatusCode);

    [Fact]
    public async Task Responses_with_patient_data_are_not_cached()
    {
        var created = await BookAsync("2026-12-14T08:00:00");
        Assert.True(created.Headers.CacheControl?.NoStore);

        var body = await created.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>();
        var lookup = new HttpRequestMessage(HttpMethod.Get, created.Headers.Location);
        lookup.Headers.Add(AccessCode.Header, body.GetProperty("accessCode").GetString());
        var response = await _http.SendAsync(lookup);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
    }

    [Theory]
    [InlineData("203.0.113.7", "203.0.113.7")]
    [InlineData("::ffff:203.0.113.7", "203.0.113.7")]
    [InlineData("2001:db8:1:2:aaaa::1", "2001:db8:1:2::/64")]
    public void Addresses_in_the_same_IPv6_network_count_together(string ip, string expected) =>
        Assert.Equal(expected, Visitor.Network(IPAddress.Parse(ip)));

    [Fact]
    public async Task Window_never_exceeds_the_limit_with_simultaneous_uses()
    {
        var window = new UsageWindow(new FakeTimeProvider(), 3, TimeSpan.FromMinutes(1));
        var uses = await Task.WhenAll(Enumerable.Range(0, 50).Select(_ => Task.Run(() => window.Record("a"))));
        Assert.Equal(3, uses.Count(u => u is not null));
    }
}
