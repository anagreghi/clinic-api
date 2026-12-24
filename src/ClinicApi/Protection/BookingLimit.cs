using ClinicApi.Scheduling;
using Microsoft.Extensions.Options;

namespace ClinicApi.Protection;

/// <summary>Limits how many sessions the same visitor books in 24 hours. Only successful bookings count.</summary>
public sealed class BookingLimit(TimeProvider clock, IOptions<SchedulingOptions> options)
{
    private readonly UsageWindow _bookings = new(clock, options.Value.BookingsPerDay, TimeSpan.FromDays(1));

    public DateTimeOffset? Record(string visitor) => _bookings.Record(visitor);
    public void Release(string visitor, DateTimeOffset use) => _bookings.Release(visitor, use);
}
