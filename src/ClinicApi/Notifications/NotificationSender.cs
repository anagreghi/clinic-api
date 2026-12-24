using System.Globalization;
using ClinicApi.Domain;
using Microsoft.Extensions.Options;

namespace ClinicApi.Notifications;

/// <summary>
/// Sends notices in the background through Brevo's HTTP API (Render's free plan blocks the SMTP ports).
/// A failed send goes to the log and never affects the booking.
/// </summary>
public sealed class NotificationSender(
    NotificationQueue queue, IHttpClientFactory http, IOptions<NotificationOptions> options, ILogger<NotificationSender> log)
    : BackgroundService
{
    public const string ClientName = "brevo";

    private readonly NotificationOptions _options = options.Value;

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(_options.ApiKey) || string.IsNullOrWhiteSpace(_options.Sender))
            log.LogInformation("Email notices are off: set Notifications:ApiKey and Notifications:Sender.");

        await foreach (var notice in queue.Reader.ReadAllAsync(ct))
        {
            try
            {
                await SendAsync(notice, ct);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                log.LogError(ex, "Failed to notify the professional about {Protocol}", notice.Protocol);
            }
        }
    }

    private async Task SendAsync(BookingNotice notice, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(_options.ApiKey) || string.IsNullOrWhiteSpace(_options.Sender))
            return;
        if (_options.RecipientFor(notice.ProfessionalId) is not { } recipient)
        {
            log.LogWarning("No email configured for {Professional}; {Protocol} was not notified",
                notice.ProfessionalId, notice.Protocol);
            return;
        }

        var when = notice.Start.ToString("ddd, MMM d, yyyy 'at' HH:mm", CultureInfo.InvariantCulture);
        var mode = notice.Mode == AppointmentMode.InPerson ? "in person" : "online";
        var text = $"""
            Hello {notice.Professional},

            A new session has been booked with you:

            {notice.Service} ({mode})
            {when}
            Protocol: {notice.Protocol}

            The patient's details are in the clinic dashboard.
            {_options.DashboardUrl}
            """.TrimEnd();

        using var request = new HttpRequestMessage(HttpMethod.Post, "https://api.brevo.com/v3/smtp/email")
        {
            Content = JsonContent.Create(new
            {
                sender = new { name = "Acolher", email = _options.Sender },
                to = new[] { new { email = recipient, name = notice.Professional } },
                subject = $"New session: {when}",
                textContent = text,
            }),
        };
        request.Headers.Add("api-key", _options.ApiKey);

        using var response = await http.CreateClient(ClientName).SendAsync(request, ct);
        if (response.IsSuccessStatusCode)
            log.LogInformation("Notice for {Protocol} sent", notice.Protocol);
        else
            log.LogError("Brevo rejected the notice for {Protocol}: {Status} {Body}",
                notice.Protocol, (int)response.StatusCode, await response.Content.ReadAsStringAsync(ct));
    }
}
