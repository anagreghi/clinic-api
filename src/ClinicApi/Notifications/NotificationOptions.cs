namespace ClinicApi.Notifications;

/// <summary>Email notice to the professional. Without an API key, sender or recipient, notices are turned off.</summary>
public sealed class NotificationOptions
{
    /// <summary>Brevo API key. Comes from an environment variable, never from the repository.</summary>
    public string? ApiKey { get; set; }

    /// <summary>Sender address verified in Brevo.</summary>
    public string? Sender { get; set; }

    /// <summary>Each professional's email, by id (marina, rafael, beatriz).</summary>
    public Dictionary<string, string> Emails { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Used when the professional has no email of their own configured.</summary>
    public string? DefaultEmail { get; set; }

    /// <summary>Optional link to the staff dashboard, included in the email.</summary>
    public string? DashboardUrl { get; set; }

    public string? RecipientFor(string professionalId) =>
        Emails.TryGetValue(professionalId, out var email) && !string.IsNullOrWhiteSpace(email) ? email
        : string.IsNullOrWhiteSpace(DefaultEmail) ? null : DefaultEmail;
}
