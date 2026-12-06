using Infobase.Registers;

namespace Infobase.Tests;

public sealed class RegisterPeriodTests
{
    private static readonly TimeZoneInfo Plus3 = TimeZoneInfo.CreateCustomTimeZone("UTC+03", TimeSpan.FromHours(3), "UTC+03", "UTC+03");

    private static readonly DateTimeOffset March15 = new(2026, 3, 15, 10, 30, 45, 678, Plus3.BaseUtcOffset);

    private static DateTimeOffset Plus3Time(int year, int month, int day, int hour = 0, int minute = 0, int second = 0) =>
        new(year, month, day, hour, minute, second, Plus3.BaseUtcOffset);

    [Fact]
    public void Day_drops_the_time()
    {
        Assert.Equal(Plus3Time(2026, 3, 15), RegisterPeriod.Normalize(RegisterPeriodicity.Day, March15, Plus3));
    }

    [Fact]
    public void Second_drops_the_fractions_of_a_second()
    {
        Assert.Equal(Plus3Time(2026, 3, 15, 10, 30, 45), RegisterPeriod.Normalize(RegisterPeriodicity.Second, March15, Plus3));
    }

    [Fact]
    public void Week_starts_on_Monday()
    {
        // March 15 of 2026 is a Sunday.
        Assert.Equal(Plus3Time(2026, 3, 9), RegisterPeriod.Normalize(RegisterPeriodicity.Week, March15, Plus3));
    }

    [Theory]
    [InlineData(5, 1)]
    [InlineData(10, 1)]
    [InlineData(15, 11)]
    [InlineData(25, 21)]
    [InlineData(31, 21)]
    public void Decade_is_days_1_to_10_11_to_20_and_21_to_the_end(int day, int startDay)
    {
        var normalized = RegisterPeriod.Normalize(RegisterPeriodicity.Decade, Plus3Time(2026, 3, day), Plus3);

        Assert.Equal(Plus3Time(2026, 3, startDay), normalized);
    }

    [Fact]
    public void Month_Quarter_HalfYear_and_Year_start_at_the_first_day()
    {
        Assert.Equal(Plus3Time(2026, 3, 1), RegisterPeriod.Normalize(RegisterPeriodicity.Month, March15, Plus3));
        Assert.Equal(Plus3Time(2026, 4, 1), RegisterPeriod.Normalize(RegisterPeriodicity.Quarter, Plus3Time(2026, 5, 15), Plus3));
        Assert.Equal(Plus3Time(2026, 7, 1), RegisterPeriod.Normalize(RegisterPeriodicity.HalfYear, Plus3Time(2026, 9, 15), Plus3));
        Assert.Equal(Plus3Time(2026, 1, 1), RegisterPeriod.Normalize(RegisterPeriodicity.Year, March15, Plus3));
    }

    [Fact]
    public void NonPeriodic_keeps_the_value()
    {
        Assert.Equal(March15, RegisterPeriod.Normalize(RegisterPeriodicity.NonPeriodic, March15, Plus3));
    }

    [Fact]
    public void A_start_before_the_first_moment_of_the_clock_answers_the_first_moment()
    {
        // East of UTC the first day of year 1 starts before the first moment a DateTimeOffset holds.
        var firstDay = new DateTimeOffset(1, 1, 1, 10, 0, 0, TimeSpan.Zero);
        var lastMinuteOfTheDay = new DateTimeOffset(1, 1, 1, 20, 59, 59, TimeSpan.Zero);
        var nextDay = new DateTimeOffset(1, 1, 1, 21, 0, 0, TimeSpan.Zero);

        Assert.Equal(DateTimeOffset.MinValue, RegisterPeriod.Normalize(RegisterPeriodicity.Day, firstDay, Plus3));
        Assert.Equal(DateTimeOffset.MinValue, RegisterPeriod.Normalize(RegisterPeriodicity.Day, DateTimeOffset.MinValue, Plus3));
        Assert.Equal(DateTimeOffset.MinValue, RegisterPeriod.Normalize(RegisterPeriodicity.Day, lastMinuteOfTheDay, Plus3));
        Assert.Equal(Plus3Time(1, 1, 2), RegisterPeriod.Normalize(RegisterPeriodicity.Day, nextDay, Plus3));
    }

    [Fact]
    public void The_interval_is_counted_in_the_time_zone()
    {
        // 00:30 of March 15 at UTC+5 is still March 14 at UTC+3.
        var value = new DateTimeOffset(2026, 3, 15, 0, 30, 0, TimeSpan.FromHours(5));

        Assert.Equal(Plus3Time(2026, 3, 14), RegisterPeriod.Normalize(RegisterPeriodicity.Day, value, Plus3));
    }

    [Fact]
    public void The_offset_is_the_one_of_the_start_of_the_interval()
    {
        // In New York the clocks go forward on March 8 of 2026: noon is UTC-4, midnight is UTC-5.
        var zone = TimeZoneInfo.FindSystemTimeZoneById("America/New_York");
        var noon = new DateTimeOffset(2026, 3, 8, 12, 0, 0, TimeSpan.FromHours(-4));

        var normalized = RegisterPeriod.Normalize(RegisterPeriodicity.Day, noon, zone);

        Assert.Equal(new DateTimeOffset(2026, 3, 8, 5, 0, 0, TimeSpan.Zero), normalized.UtcDateTime);
        Assert.Equal(TimeSpan.FromHours(-5), normalized.Offset);
    }
}
