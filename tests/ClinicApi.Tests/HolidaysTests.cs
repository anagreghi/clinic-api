using ClinicApi.Domain;

namespace ClinicApi.Tests;

public class HolidaysTests
{
    [Theory]
    [InlineData(2024, 3, 31)]
    [InlineData(2025, 4, 20)]
    [InlineData(2026, 4, 5)]
    [InlineData(2027, 3, 28)]
    public void Easter_is_computed_correctly(int year, int month, int day) =>
        Assert.Equal(new DateOnly(year, month, day), Holidays.Easter(year));

    [Theory]
    [InlineData(2026, 12, 25, "Christmas Day")]
    [InlineData(2027, 2, 8, "Carnival")]
    [InlineData(2027, 3, 26, "Good Friday")]
    [InlineData(2027, 5, 27, "Corpus Christi")]
    public void Recognises_fixed_and_movable_holidays(int year, int month, int day, string name) =>
        Assert.Equal(name, Holidays.Name(new DateOnly(year, month, day)));
}
