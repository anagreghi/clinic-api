using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Channels;
using ClinicApi.Notifications;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;

namespace ClinicApi.Tests;

public sealed class NotificationTests : IDisposable
{
    private readonly ApiFactory _api = new();
    private readonly FakeBrevo _brevo = new();

    public void Dispose() => _api.Dispose();

    private HttpClient Start(params (string Key, string Value)[] config) => _api.WithWebHostBuilder(b =>
    {
        foreach (var (key, value) in config)
            b.UseSetting($"Notifications:{key}", value);
        b.ConfigureServices(s => s.AddHttpClient(NotificationSender.ClientName).ConfigurePrimaryHttpMessageHandler(() => _brevo));
    }).CreateClient();

    private static Task<HttpResponseMessage> BookAsync(HttpClient http, string professional = "marina", int hour = 8) =>
        http.PostAsJsonAsync("/api/appointments", new
        {
            serviceId = "individual", professionalId = professional, start = new DateTime(2026, 12, 14, hour, 0, 0),
            mode = "InPerson", name = "Confidential Patient", email = "patient@test.com",
            phone = "(43) 99999-9999", message = "private matter", privacyConsent = true,
        });

    [Fact]
    public async Task Notifies_the_professional_without_exposing_patient_data()
    {
        using var http = Start(("ApiKey", "key"), ("Sender", "clinic@test.com"),
            ("Emails:marina", "marina@test.com"), ("DefaultEmail", "general@test.com"),
            ("DashboardUrl", "https://example.com/dashboard"));

        Assert.Equal(HttpStatusCode.Created, (await BookAsync(http)).StatusCode);

        var (key, body) = await _brevo.NextAsync();
        var json = JsonDocument.Parse(body).RootElement;
        var text = json.GetProperty("textContent").GetString()!;
        Assert.Equal("key", key);
        Assert.Equal("clinic@test.com", json.GetProperty("sender").GetProperty("email").GetString());
        Assert.Equal("marina@test.com", json.GetProperty("to")[0].GetProperty("email").GetString());
        Assert.Contains("Mon, Dec 14, 2026 at 08:00", text);
        Assert.Contains("ACL-261214-", text);
        Assert.Contains("/dashboard", text);
        foreach (var data in new[] { "Confidential", "patient@test.com", "99999", "private" })
            Assert.DoesNotContain(data, body);
    }

    [Fact]
    public async Task Without_own_email_uses_the_default()
    {
        using var http = Start(("ApiKey", "key"), ("Sender", "clinic@test.com"), ("DefaultEmail", "general@test.com"));

        await BookAsync(http);

        Assert.Contains("general@test.com", (await _brevo.NextAsync()).Body);
    }

    [Fact]
    public async Task Send_failure_does_not_block_the_booking_or_later_notices()
    {
        using var http = Start(("ApiKey", "key"), ("Sender", "clinic@test.com"), ("DefaultEmail", "general@test.com"));
        _brevo.FailNext = true;

        Assert.Equal(HttpStatusCode.Created, (await BookAsync(http)).StatusCode);
        await _brevo.NextAsync();

        Assert.Equal(HttpStatusCode.Created, (await BookAsync(http, hour: 14)).StatusCode);
        Assert.Contains("14:00", (await _brevo.NextAsync()).Body);
    }

    [Fact]
    public async Task Rejected_slot_sends_no_notice()
    {
        using var http = Start(("ApiKey", "key"), ("Sender", "clinic@test.com"), ("DefaultEmail", "general@test.com"));

        await BookAsync(http);
        Assert.Equal(HttpStatusCode.Conflict, (await BookAsync(http)).StatusCode);
        await BookAsync(http, hour: 14);

        // the queue is ordered: had the rejection produced a notice, it would arrive before the 14:00 one
        Assert.Contains("08:00", (await _brevo.NextAsync()).Body);
        Assert.Contains("14:00", (await _brevo.NextAsync()).Body);
    }

    private sealed class FakeBrevo : HttpMessageHandler
    {
        private readonly Channel<(string Key, string Body)> _received = Channel.CreateUnbounded<(string, string)>();

        public bool FailNext { get; set; }

        public async Task<(string Key, string Body)> NextAsync() =>
            await _received.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var fail = FailNext;
            FailNext = false;
            // re-serialises without \u00XX escapes for the text checks
            var body = JsonSerializer.Serialize(await request.Content!.ReadFromJsonAsync<JsonElement>(ct),
                new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
            _received.Writer.TryWrite((request.Headers.GetValues("api-key").Single(), body));
            return fail ? throw new HttpRequestException("no network") : new HttpResponseMessage(HttpStatusCode.Created);
        }
    }
}
