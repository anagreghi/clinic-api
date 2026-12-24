using System.Threading.Channels;
using ClinicApi.Domain;

namespace ClinicApi.Notifications;

/// <summary>
/// What goes in the email. No patient name, contact details or message: that is health data and stays in the dashboard.
/// </summary>
public sealed record BookingNotice(
    string Protocol, string ProfessionalId, string Professional, string Service, DateTime Start, AppointmentMode Mode);

/// <summary>In-memory queue: the patient doesn't wait for the email to go out to get the confirmation.</summary>
public sealed class NotificationQueue
{
    private readonly Channel<BookingNotice> _channel = Channel.CreateBounded<BookingNotice>(200);

    public ChannelReader<BookingNotice> Reader => _channel.Reader;

    /// <summary>Returns false if the queue is full; the appointment still stands.</summary>
    public bool Enqueue(Appointment a) => _channel.Writer.TryWrite(new BookingNotice(
        a.Protocol, a.ProfessionalId, a.Professional!.Name, a.Service!.Name, a.Start, a.Mode));
}
