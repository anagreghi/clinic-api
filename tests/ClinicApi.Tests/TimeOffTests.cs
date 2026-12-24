using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using ClinicApi.Contracts;
using Microsoft.AspNetCore.Hosting;

namespace ClinicApi.Tests;

public sealed class TimeOffTests : IDisposable
{
    private const string Route = "/api/dashboard/time-off";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly ApiFactory _api = new();
    private readonly HttpClient _http;

    public TimeOffTests() => _http = _api.WithWebHostBuilder(b => b
        .UseSetting("Dashboard:Password", "p-admin")
        .UseSetting("Dashboard:Passwords:marina", "p-marina")
        .UseSetting("Dashboard:Passwords:rafael", "p-rafael")).CreateClient();

    public void Dispose() => _api.Dispose();

    private async Task SignInAsync(string username)
    {
        var response = await _http.PostAsJsonAsync("/api/dashboard/login", new { username, password = $"p-{username}" });
        var login = await response.Content.ReadFromJsonAsync<LoginResponse>(Json);
        _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", login!.Token);
    }

    private Task<HttpResponseMessage> AddTimeOffAsync(string from, string to, string? startTime = null, string? endTime = null,
        string? professionalId = null) =>
        _http.PostAsJsonAsync(Route, new { professionalId, from, to, startTime, endTime });

    private static async Task<TimeOffCreatedResponse> ReadAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<TimeOffCreatedResponse>(Json))!;
    }

    private async Task<List<string>> SlotsAsync(string professional, string date)
    {
        var availability = await _http.GetFromJsonAsync<AvailabilityResponse>(
            $"/api/availability?serviceId=individual&professionalId={professional}&date={date}", Json);
        return availability!.Days.SelectMany(d => d.Professionals).SelectMany(p => p.Slots).ToList();
    }

    private Task<HttpResponseMessage> BookAsync(string start) => _http.PostAsJsonAsync("/api/appointments", new
    {
        serviceId = "individual", professionalId = "marina", start, mode = "InPerson",
        name = "Test Patient", email = "p@test.com", phone = "(43) 99999-9999", privacyConsent = true,
    });

    [Fact]
    public async Task Blocked_day_leaves_availability_and_rejects_bookings_until_removed()
    {
        var before = await SlotsAsync("marina", "2026-12-14");
        Assert.NotEmpty(before);
        await SignInAsync("marina");

        var created = await ReadAsync(await AddTimeOffAsync("2026-12-14", "2026-12-15"));

        Assert.Equal("marina", created.TimeOff.ProfessionalId);
        Assert.Empty(await SlotsAsync("marina", "2026-12-14"));
        Assert.Equal(HttpStatusCode.Conflict, (await BookAsync("2026-12-14T08:00:00")).StatusCode);

        Assert.Equal(HttpStatusCode.NoContent, (await _http.DeleteAsync($"{Route}/{created.TimeOff.Id}")).StatusCode);
        Assert.Equal(before, await SlotsAsync("marina", "2026-12-14"));
    }

    [Fact]
    public async Task Time_range_removes_only_the_affected_slots()
    {
        await SignInAsync("marina");
        // 50-min sessions at 8, 9, 10, 11...: 9:30 hits the 9:00 one; the 11:00 one only touches the end
        await ReadAsync(await AddTimeOffAsync("2026-12-14", "2026-12-14", "09:30:00", "11:00:00"));

        var slots = await SlotsAsync("marina", "2026-12-14");
        Assert.Contains("08:00", slots);
        Assert.DoesNotContain("09:00", slots);
        Assert.DoesNotContain("10:00", slots);
        Assert.Contains("11:00", slots);
        Assert.Contains("14:00", slots);
    }

    [Fact]
    public async Task Already_booked_session_stays_and_is_reported()
    {
        Assert.Equal(HttpStatusCode.Created, (await BookAsync("2026-12-14T08:00:00")).StatusCode);
        await SignInAsync("marina");

        Assert.Equal(0, (await ReadAsync(await AddTimeOffAsync("2026-12-14", "2026-12-14", "14:00:00", "18:00:00"))).BookedSessions);
        Assert.Equal(1, (await ReadAsync(await AddTimeOffAsync("2026-12-14", "2026-12-14"))).BookedSessions);
        var sessions = await _http.GetFromJsonAsync<List<DashboardAppointmentResponse>>("/api/dashboard/appointments", Json);
        Assert.Equal(Domain.AppointmentStatus.Confirmed, Assert.Single(sessions!).Status);
    }

    [Fact]
    public async Task Each_professional_manages_only_their_own_time_off()
    {
        await SignInAsync("rafael");
        var rafaels = (await ReadAsync(await AddTimeOffAsync("2026-12-15", "2026-12-15"))).TimeOff;

        await SignInAsync("marina");
        Assert.Empty((await _http.GetFromJsonAsync<List<TimeOffResponse>>(Route, Json))!);
        Assert.Equal(HttpStatusCode.NotFound, (await _http.DeleteAsync($"{Route}/{rafaels.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest,
            (await AddTimeOffAsync("2026-12-15", "2026-12-15", professionalId: "rafael")).StatusCode);

        await SignInAsync("admin");
        Assert.Equal(HttpStatusCode.BadRequest, (await AddTimeOffAsync("2026-12-14", "2026-12-14")).StatusCode);
        await ReadAsync(await AddTimeOffAsync("2026-12-14", "2026-12-14", professionalId: "marina"));
        Assert.Equal(["marina", "rafael"],
            (await _http.GetFromJsonAsync<List<TimeOffResponse>>(Route, Json))!.Select(t => t.ProfessionalId));
    }

    [Fact]
    public async Task Without_signing_in_cannot_see_or_create_time_off()
    {
        Assert.Equal(HttpStatusCode.Unauthorized, (await _http.GetAsync(Route)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await AddTimeOffAsync("2026-12-14", "2026-12-14")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await _http.DeleteAsync($"{Route}/1")).StatusCode);
    }

    [Fact]
    public async Task Invalid_period_is_rejected()
    {
        await SignInAsync("marina");
        Assert.Equal(HttpStatusCode.BadRequest, (await AddTimeOffAsync("2026-12-15", "2026-12-14")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await AddTimeOffAsync("2026-12-01", "2026-12-02")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await AddTimeOffAsync("2026-12-14", "2026-12-14", "09:00:00")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest,
            (await AddTimeOffAsync("2026-12-14", "2026-12-14", "10:00:00", "09:00:00")).StatusCode);
    }
}
