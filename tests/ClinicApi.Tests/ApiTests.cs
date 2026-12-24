using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using ClinicApi.Contracts;
using ClinicApi.Domain;
using ClinicApi.Scheduling;
using Microsoft.AspNetCore.Mvc;

namespace ClinicApi.Tests;

public sealed class ApiTests : IDisposable
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
    };

    // Monday 14 Dec 2026: Marina works 8–12 and 14–18
    private static readonly DateTime Monday8Am = new(2026, 12, 14, 8, 0, 0);

    private readonly ApiFactory _api = new();
    private readonly HttpClient _http;

    public ApiTests() => _http = _api.CreateClient();

    public void Dispose() => _api.Dispose();

    private static NewAppointmentRequest Request(string service = "individual", string professional = "marina",
        DateTime? start = null, AppointmentMode mode = AppointmentMode.InPerson) => new()
    {
        ServiceId = service,
        ProfessionalId = professional,
        Start = start ?? Monday8Am,
        Mode = mode,
        Name = "Test Patient",
        Email = "patient@test.com",
        Phone = "(43) 99999-9999",
        PrivacyConsent = true,
    };

    private async Task<AppointmentCreatedResponse> BookAsync(NewAppointmentRequest? request = null)
    {
        var response = await _http.PostAsJsonAsync("/api/appointments", request ?? Request(), Json);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<AppointmentCreatedResponse>(Json))!;
    }

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string url, string? code)
    {
        var req = new HttpRequestMessage(method, url);
        if (code is not null)
            req.Headers.Add(AccessCode.Header, code);
        return await _http.SendAsync(req);
    }

    private async Task<List<string>> SlotsAsync(string service, string professional, DateOnly date)
    {
        var availability = await _http.GetFromJsonAsync<AvailabilityResponse>(
            $"/api/availability?serviceId={service}&professionalId={professional}&date={date:yyyy-MM-dd}", Json);
        return availability!.Days.SelectMany(d => d.Professionals).SelectMany(p => p.Slots).ToList();
    }

    [Fact]
    public async Task Lists_seeded_services_and_professionals()
    {
        var services = await _http.GetFromJsonAsync<List<ServiceResponse>>("/api/services", Json);
        var professionals = await _http.GetFromJsonAsync<List<ProfessionalResponse>>("/api/professionals", Json);

        Assert.Equal(["individual", "couples", "child", "assessment"], services!.Select(s => s.Id));
        Assert.Equal(3, professionals!.Count);
        Assert.Contains("couples", professionals.Single(p => p.Id == "marina").Services);
    }

    [Fact]
    public async Task Availability_respects_duration_buffer_and_working_hours()
    {
        var slots = await SlotsAsync("couples", "marina", DateOnly.FromDateTime(Monday8Am));
        // 80 min + 10 min buffer, within the 8–12 and 14–18 windows
        Assert.Equal(["08:00", "09:30", "14:00", "15:30"], slots);
    }

    [Fact]
    public async Task Availability_without_date_skips_holidays_and_days_off()
    {
        var availability = await _http.GetFromJsonAsync<AvailabilityResponse>(
            "/api/availability?serviceId=couples", Json);

        Assert.NotEmpty(availability!.Days);
        Assert.DoesNotContain(availability.Days, d => d.Date == new DateOnly(2026, 12, 25));
        Assert.All(availability.Days, d => Assert.Contains(d.DayOfWeek,
            new[] { DayOfWeek.Monday, DayOfWeek.Wednesday, DayOfWeek.Friday }));
    }

    [Fact]
    public async Task Availability_for_unknown_service_returns_404()
    {
        var response = await _http.GetAsync("/api/availability?serviceId=xyz");
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Booking_returns_201_with_protocol_access_code_and_location()
    {
        var response = await _http.PostAsJsonAsync("/api/appointments", Request(), Json);
        var body = await response.Content.ReadFromJsonAsync<AppointmentCreatedResponse>(Json);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Matches(@"^ACL-261214-[A-Z2-9]{4}$", body!.Appointment.Protocol);
        Assert.Equal(8, body.AccessCode.Length);
        Assert.Equal(Monday8Am.AddMinutes(50), body.Appointment.End);
        Assert.EndsWith($"/api/appointments/{body.Appointment.Protocol}", response.Headers.Location!.ToString());
    }

    [Fact]
    public async Task Booked_slot_leaves_availability()
    {
        await BookAsync();
        var slots = await SlotsAsync("individual", "marina", DateOnly.FromDateTime(Monday8Am));
        Assert.DoesNotContain("08:00", slots);
        Assert.Contains("09:00", slots);
    }

    [Fact]
    public async Task Long_session_blocks_overlapping_slots()
    {
        // couples 9:30–10:50 + 10 min buffer → individual at 9:00 and 10:00 conflict, 11:00 stays free
        await BookAsync(Request("couples", start: Monday8Am.AddMinutes(90)));
        var slots = await SlotsAsync("individual", "marina", DateOnly.FromDateTime(Monday8Am));
        Assert.Equal(["08:00", "11:00", "14:00", "15:00", "16:00", "17:00"], slots);
    }

    [Fact]
    public async Task Cannot_book_the_same_slot_twice()
    {
        await BookAsync();
        var response = await _http.PostAsJsonAsync("/api/appointments", Request(), Json);
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    }

    [Fact]
    public async Task Concurrent_bookings_of_the_same_slot_only_one_wins()
    {
        var responses = await Task.WhenAll(Enumerable.Range(0, 5)
            .Select(_ => _http.PostAsJsonAsync("/api/appointments", Request(), Json)));

        Assert.Single(responses, r => r.StatusCode == HttpStatusCode.Created);
        Assert.Equal(4, responses.Count(r => r.StatusCode == HttpStatusCode.Conflict));
    }

    [Theory]
    [InlineData("2026-12-14T08:30:00")] // off the grid
    [InlineData("2026-12-15T08:00:00")] // Tuesday: Marina doesn't work
    [InlineData("2026-12-25T08:00:00")] // Christmas Day
    [InlineData("2026-12-10T14:00:00")] // today, less than 12 h notice
    [InlineData("2027-02-01T08:00:00")] // more than 21 days ahead
    public async Task Rejects_slots_that_break_the_rules(string start)
    {
        var response = await _http.PostAsJsonAsync("/api/appointments", Request(start: DateTime.Parse(start)), Json);
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    }

    [Fact]
    public async Task Validates_fields_and_returns_errors_per_field()
    {
        var request = Request();
        request.Email = "no-at-sign";
        request.Phone = "123";
        request.PrivacyConsent = false;

        var response = await _http.PostAsJsonAsync("/api/appointments", request, Json);
        var problem = await response.Content.ReadFromJsonAsync<ValidationProblemDetails>(Json);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("Email", problem!.Errors.Keys);
        Assert.Contains("Phone", problem.Errors.Keys);
        Assert.Contains("PrivacyConsent", problem.Errors.Keys);
    }

    [Fact]
    public async Task Rejects_professional_who_does_not_offer_the_service()
    {
        var response = await _http.PostAsJsonAsync("/api/appointments", Request("child", "marina"), Json);
        var problem = await response.Content.ReadFromJsonAsync<ValidationProblemDetails>(Json);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("professionalId", problem!.Errors.Keys);
    }

    [Fact]
    public async Task Rejects_online_mode_for_in_person_only_service()
    {
        var request = Request("child", "beatriz", Monday8Am, AppointmentMode.Online);
        var response = await _http.PostAsJsonAsync("/api/appointments", request, Json);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Lookup_requires_the_correct_access_code()
    {
        var created = await BookAsync();
        var url = $"/api/appointments/{created.Appointment.Protocol}";

        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(HttpMethod.Get, url, null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(HttpMethod.Get, url, "WRONG222")).StatusCode);

        var ok = await SendAsync(HttpMethod.Get, url, created.AccessCode.ToLowerInvariant());
        var appointment = await ok.Content.ReadFromJsonAsync<AppointmentResponse>(Json);
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        Assert.Equal(AppointmentStatus.Confirmed, appointment!.Status);
        Assert.Equal("Marina Costa", appointment.Professional);
    }

    [Fact]
    public async Task Cancelling_frees_the_slot()
    {
        var created = await BookAsync();
        var response = await SendAsync(HttpMethod.Post,
            $"/api/appointments/{created.Appointment.Protocol}/cancel", created.AccessCode);
        var cancelled = await response.Content.ReadFromJsonAsync<AppointmentResponse>(Json);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(AppointmentStatus.Cancelled, cancelled!.Status);
        Assert.Contains("08:00", await SlotsAsync("individual", "marina", DateOnly.FromDateTime(Monday8Am)));

        // the same slot can be booked again
        await BookAsync();
    }

    [Fact]
    public async Task Cannot_cancel_twice()
    {
        var created = await BookAsync();
        var url = $"/api/appointments/{created.Appointment.Protocol}/cancel";
        await SendAsync(HttpMethod.Post, url, created.AccessCode);

        var second = await SendAsync(HttpMethod.Post, url, created.AccessCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, second.StatusCode);
    }

    [Fact]
    public async Task Cannot_cancel_online_less_than_24_hours_before()
    {
        var created = await BookAsync();
        // moves to Sunday 13 Dec at 10 AM (Brasília): 22 h before the session
        _api.Clock.SetUtcNow(new DateTimeOffset(2026, 12, 13, 13, 0, 0, TimeSpan.Zero));

        var response = await SendAsync(HttpMethod.Post,
            $"/api/appointments/{created.Appointment.Protocol}/cancel", created.AccessCode);
        var problem = await response.Content.ReadFromJsonAsync<ProblemDetails>(Json);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Contains("24 hours", problem!.Detail);
    }

    [Fact]
    public async Task Docs_and_health_check_respond()
    {
        Assert.Equal(HttpStatusCode.OK, (await _http.GetAsync("/openapi/v1.json")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await _http.GetAsync("/docs")).StatusCode);
        Assert.Equal("Healthy", await _http.GetStringAsync("/health"));
    }
}
