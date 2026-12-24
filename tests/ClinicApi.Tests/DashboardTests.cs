using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using ClinicApi.Contracts;
using ClinicApi.Dashboard;
using ClinicApi.Domain;
using Microsoft.AspNetCore.Hosting;

namespace ClinicApi.Tests;

public sealed class DashboardTests : IDisposable
{
    private const string Password = "test-only-password";
    private const string Route = "/api/dashboard/appointments";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly ApiFactory _api = new();
    private readonly HttpClient _http;

    public DashboardTests() => _http = _api.WithWebHostBuilder(b => b
        .UseSetting("Dashboard:Password", Password)
        .UseSetting("Dashboard:Passwords:marina", "marinas-password")
        .UseSetting("Dashboard:Passwords:rafael", "rafaels-password")).CreateClient();

    public void Dispose() => _api.Dispose();

    private async Task<LoginResponse> SignInAsync(string username = "admin", string password = Password)
    {
        var response = await _http.PostAsJsonAsync("/api/dashboard/login", new { username, password });
        var login = await response.Content.ReadFromJsonAsync<LoginResponse>(Json);
        _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", login!.Token);
        return login;
    }

    private async Task<AppointmentResponse> BookAsync(string professional, DateTime start)
    {
        var response = await _http.PostAsJsonAsync("/api/appointments", new NewAppointmentRequest
        {
            ServiceId = "individual", ProfessionalId = professional, Start = start, Name = "Test Patient",
            Email = "patient@test.com", Phone = "(43) 99999-9999", PrivacyConsent = true,
        }, Json);
        return (await response.Content.ReadFromJsonAsync<AppointmentCreatedResponse>(Json))!.Appointment;
    }

    private Task<List<DashboardAppointmentResponse>?> ListAsync(string filter = "") =>
        _http.GetFromJsonAsync<List<DashboardAppointmentResponse>>(Route + filter, Json);

    [Fact]
    public async Task Without_token_or_with_invalid_token_cannot_see_the_schedule()
    {
        Assert.Equal(HttpStatusCode.Unauthorized, (await _http.GetAsync(Route)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await _http.PostAsync($"{Route}/ACL-1/cancel", null)).StatusCode);

        _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "made-up");
        Assert.Equal(HttpStatusCode.Unauthorized, (await _http.GetAsync(Route)).StatusCode);
    }

    [Fact]
    public async Task Wrong_password_is_rejected() =>
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await _http.PostAsJsonAsync("/api/dashboard/login", new { username = "admin", password = "wrong" })).StatusCode);

    [Fact]
    public async Task Without_a_configured_password_nobody_signs_in()
    {
        using var http = _api.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await http.PostAsJsonAsync("/api/dashboard/login", new { username = "admin", password = "anything" })).StatusCode);
    }

    [Fact]
    public async Task Token_expires()
    {
        await SignInAsync();
        Assert.Equal(HttpStatusCode.OK, (await _http.GetAsync(Route)).StatusCode);
        _api.Clock.Advance(DashboardAccess.TokenLifetime + TimeSpan.FromMinutes(1));
        Assert.Equal(HttpStatusCode.Unauthorized, (await _http.GetAsync(Route)).StatusCode);
    }

    [Fact]
    public async Task Lists_in_order_with_patient_details_and_filters()
    {
        await BookAsync("rafael", new(2026, 12, 15, 13, 0, 0));
        await BookAsync("marina", new(2026, 12, 14, 8, 0, 0));
        await SignInAsync();

        var all = await ListAsync();
        Assert.Equal(["marina", "rafael"], all!.Select(a => a.ProfessionalId));
        Assert.Equal("(43) 99999-9999", all![0].Phone);

        Assert.Equal("rafael", Assert.Single((await ListAsync("?professionalId=rafael"))!).ProfessionalId);
        Assert.Equal("marina", Assert.Single((await ListAsync("?to=2026-12-14"))!).ProfessionalId);
        Assert.Equal("rafael", Assert.Single((await ListAsync("?from=2026-12-15"))!).ProfessionalId);
    }

    [Fact]
    public async Task Professional_sees_only_their_own_sessions()
    {
        await BookAsync("rafael", new(2026, 12, 15, 13, 0, 0));
        await BookAsync("marina", new(2026, 12, 14, 8, 0, 0));

        Assert.Equal("marina", (await SignInAsync("Marina", "marinas-password")).ProfessionalId);
        Assert.Equal("marina", Assert.Single((await ListAsync())!).ProfessionalId);
        Assert.Empty((await ListAsync("?professionalId=rafael"))!);

        Assert.Null((await SignInAsync("admin")).ProfessionalId);
        Assert.Equal(2, (await ListAsync())!.Count);
    }

    [Fact]
    public async Task Professional_cannot_cancel_someone_elses_session()
    {
        var rafaels = await BookAsync("rafael", new(2026, 12, 15, 13, 0, 0));

        await SignInAsync("marina", "marinas-password");
        Assert.Equal(HttpStatusCode.NotFound, (await _http.PostAsync($"{Route}/{rafaels.Protocol}/cancel", null)).StatusCode);

        await SignInAsync("rafael", "rafaels-password");
        Assert.Equal(AppointmentStatus.Confirmed, Assert.Single((await ListAsync())!).Status);
        Assert.Equal(HttpStatusCode.OK, (await _http.PostAsync($"{Route}/{rafaels.Protocol}/cancel", null)).StatusCode);
    }

    [Theory]
    [InlineData("admin", "marinas-password")]
    [InlineData("rafael", "marinas-password")]
    [InlineData("marina", Password)]
    [InlineData("beatriz", Password)] // no password configured
    [InlineData("nobody", Password)]
    public async Task Password_only_works_for_its_own_user(string username, string password) =>
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await _http.PostAsJsonAsync("/api/dashboard/login", new { username, password })).StatusCode);

    [Theory]
    [InlineData(null)]
    [InlineData(" ")]
    public async Task Password_alone_is_not_enough(string? username) =>
        Assert.Equal(HttpStatusCode.BadRequest,
            (await _http.PostAsJsonAsync("/api/dashboard/login", new { username, password = Password })).StatusCode);

    [Fact]
    public async Task Changing_the_username_in_the_token_revokes_access()
    {
        var token = (await SignInAsync("marina", "marinas-password")).Token;
        foreach (var other in new[] { "admin", "rafael", "" })
        {
            _http.DefaultRequestHeaders.Authorization =
                new AuthenticationHeaderValue("Bearer", other + token[token.IndexOf('.')..]);
            Assert.Equal(HttpStatusCode.Unauthorized, (await _http.GetAsync(Route)).StatusCode);
        }
    }

    [Fact]
    public async Task Clinic_cancels_after_the_deadline_and_frees_the_slot()
    {
        var session = await BookAsync("marina", new(2026, 12, 14, 8, 0, 0));
        _api.Clock.Advance(TimeSpan.FromDays(3)); // Sunday 9 AM: less than 24 h left
        await SignInAsync();

        var response = await _http.PostAsync($"{Route}/{session.Protocol}/cancel", null);
        var cancelled = await response.Content.ReadFromJsonAsync<DashboardAppointmentResponse>(Json);

        Assert.Equal(AppointmentStatus.Cancelled, cancelled!.Status);
        var free = await _http.GetFromJsonAsync<AvailabilityResponse>(
            "/api/availability?serviceId=individual&professionalId=marina&date=2026-12-14", Json);
        Assert.Contains("08:00", free!.Days[0].Professionals[0].Slots);
        Assert.Equal(HttpStatusCode.NotFound, (await _http.PostAsync($"{Route}/ACL-NONE/cancel", null)).StatusCode);
    }
}
