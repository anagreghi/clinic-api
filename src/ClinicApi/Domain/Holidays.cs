namespace ClinicApi.Domain;

/// <summary>Brazilian national holidays (fixed and movable) on which the clinic is closed.</summary>
public static class Holidays
{
    private static readonly Dictionary<(int Month, int Day), string> Fixed = new()
    {
        [(1, 1)] = "New Year's Day",
        [(4, 21)] = "Tiradentes Day",
        [(5, 1)] = "Labour Day",
        [(9, 7)] = "Independence Day",
        [(10, 12)] = "Our Lady of Aparecida",
        [(11, 2)] = "All Souls' Day",
        [(11, 15)] = "Republic Day",
        [(11, 20)] = "Black Consciousness Day",
        [(12, 25)] = "Christmas Day",
    };

    public static bool IsHoliday(DateOnly date) => Name(date) is not null;

    public static string? Name(DateOnly date)
    {
        if (Fixed.TryGetValue((date.Month, date.Day), out var name))
            return name;

        return (date.DayNumber - Easter(date.Year).DayNumber) switch
        {
            -48 or -47 => "Carnival",
            -2 => "Good Friday",
            60 => "Corpus Christi",
            _ => null,
        };
    }

    /// <summary>Easter Sunday using the Meeus/Jones/Butcher algorithm (Gregorian calendar).</summary>
    public static DateOnly Easter(int year)
    {
        int a = year % 19, b = year / 100, c = year % 100;
        int d = b / 4, e = b % 4, f = (b + 8) / 25, g = (b - f + 1) / 3;
        int h = (19 * a + b - d - g + 15) % 30;
        int i = c / 4, k = c % 4;
        int l = (32 + 2 * e + 2 * i - h - k) % 7;
        int m = (a + 11 * h + 22 * l) / 451;
        int month = (h + l - 7 * m + 114) / 31;
        int day = (h + l - 7 * m + 114) % 31 + 1;
        return new DateOnly(year, month, day);
    }
}
