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
    public void The_last_hours_of_year_9999_east_of_UTC_are_the_first_day_of_year_10000()
    {
        // At UTC+3 the clock of year 10000 starts at 21:00 UTC. No DateTimeOffset holds that clock time: its moment stands with the offset of UTC.
        var lastSecond = new DateTimeOffset(9999, 12, 31, 20, 59, 59, TimeSpan.Zero);
        var firstMoment = new DateTimeOffset(9999, 12, 31, 21, 0, 0, TimeSpan.Zero);

        Assert.Equal(lastSecond, RegisterPeriod.Normalize(RegisterPeriodicity.Second, lastSecond, Plus3));
        Assert.Equal(Plus3Time(9999, 12, 31), RegisterPeriod.Normalize(RegisterPeriodicity.Day, lastSecond, Plus3));

        // By a second the period is where it was; by the longer intervals it is the first of January 10000.
        Assert.Equal(firstMoment, RegisterPeriod.Normalize(RegisterPeriodicity.Second, firstMoment.AddMilliseconds(500), Plus3));
        Assert.Equal(firstMoment, RegisterPeriod.Normalize(RegisterPeriodicity.Day, firstMoment, Plus3));
        Assert.Equal(TimeSpan.Zero, RegisterPeriod.Normalize(RegisterPeriodicity.Day, firstMoment, Plus3).Offset);
        Assert.Equal(firstMoment, RegisterPeriod.Normalize(RegisterPeriodicity.Decade, firstMoment, Plus3));
        Assert.Equal(firstMoment, RegisterPeriod.Normalize(RegisterPeriodicity.Month, firstMoment, Plus3));
        Assert.Equal(firstMoment, RegisterPeriod.Normalize(RegisterPeriodicity.Quarter, firstMoment, Plus3));
        Assert.Equal(firstMoment, RegisterPeriod.Normalize(RegisterPeriodicity.HalfYear, firstMoment, Plus3));
        Assert.Equal(firstMoment, RegisterPeriod.Normalize(RegisterPeriodicity.Year, firstMoment, Plus3));

        // The first of January 10000 is a Saturday: the week it lies in is that of Monday 27 December 9999.
        Assert.Equal(Plus3Time(9999, 12, 27), RegisterPeriod.Normalize(RegisterPeriodicity.Week, firstMoment, Plus3));

        // The last moment a DateTimeOffset holds is 23:59:59.9999999 UTC: at UTC+3 it is 00:59:59 on the first of January 10000.
        Assert.Equal(
            new DateTimeOffset(9999, 12, 31, 23, 59, 59, TimeSpan.Zero),
            RegisterPeriod.Normalize(RegisterPeriodicity.Second, DateTimeOffset.MaxValue, Plus3));
    }

    [Fact]
    public void The_last_hours_of_year_9999_west_of_UTC_stay_in_year_9999()
    {
        var minus5 = TimeZoneInfo.CreateCustomTimeZone("UTC-05", TimeSpan.FromHours(-5), "UTC-05", "UTC-05");
        var lastSecond = new DateTimeOffset(9999, 12, 31, 23, 59, 59, TimeSpan.Zero);

        Assert.Equal(lastSecond, RegisterPeriod.Normalize(RegisterPeriodicity.Second, lastSecond, minus5));
        Assert.Equal(
            new DateTimeOffset(9999, 12, 31, 0, 0, 0, TimeSpan.FromHours(-5)),
            RegisterPeriod.Normalize(RegisterPeriodicity.Day, lastSecond, minus5));
    }

    // The last start of interval, at UTC+3, that the clock holds for each periodicity: the first of January 10000 follows it, and nothing follows that.
    [Theory]
    [InlineData(RegisterPeriodicity.Day, 12, 31)]
    [InlineData(RegisterPeriodicity.Decade, 12, 21)]
    [InlineData(RegisterPeriodicity.Month, 12, 1)]
    [InlineData(RegisterPeriodicity.Quarter, 10, 1)]
    [InlineData(RegisterPeriodicity.HalfYear, 7, 1)]
    [InlineData(RegisterPeriodicity.Year, 1, 1)]
    public void The_first_day_of_year_10000_starts_an_interval_east_of_UTC_and_none_follows_it(RegisterPeriodicity periodicity, int month, int day)
    {
        var firstMoment = new DateTimeOffset(9999, 12, 31, 21, 0, 0, TimeSpan.Zero);
        var lastStart = Plus3Time(9999, month, day);

        Assert.Equal(firstMoment, RegisterPeriod.Next(periodicity, lastStart, Plus3));
        Assert.Null(RegisterPeriod.Next(periodicity, firstMoment, Plus3));
    }

    [Fact]
    public void No_week_follows_the_one_of_the_first_day_of_year_10000_east_of_UTC()
    {
        Assert.Equal(Plus3Time(9999, 12, 27), RegisterPeriod.Next(RegisterPeriodicity.Week, Plus3Time(9999, 12, 20), Plus3));
        Assert.Null(RegisterPeriod.Next(RegisterPeriodicity.Week, Plus3Time(9999, 12, 27), Plus3));
    }

    [Fact]
    public void No_day_of_year_10000_starts_on_the_clock_west_of_UTC()
    {
        var minus5 = TimeZoneInfo.CreateCustomTimeZone("UTC-05", TimeSpan.FromHours(-5), "UTC-05", "UTC-05");
        var lastDay = new DateTimeOffset(9999, 12, 31, 0, 0, 0, TimeSpan.FromHours(-5));

        Assert.Null(RegisterPeriod.Next(RegisterPeriodicity.Day, lastDay, minus5));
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

    // The zone, the day its summer time starts at midnight, and the offset in effect before the clocks are put forward. The zones are the ones
    // whose data is one on every platform: .NET reads America/Scoresbysund in March 2023 at UTC-2 before the jump on Ubuntu, and at UTC-1 on Windows.
    [Theory]
    [InlineData("Africa/Cairo", 2026, 4, 24, 2)]
    [InlineData("America/Havana", 2026, 3, 8, -5)]
    [InlineData("America/Santiago", 2026, 9, 6, -4)]
    [InlineData("Asia/Beirut", 2026, 3, 29, 2)]
    [InlineData("Atlantic/Azores", 2026, 3, 29, -1)]
    public void A_midnight_the_zone_skips_stands_for_the_moment_the_day_began(string zoneId, int year, int month, int day, int hours)
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById(zoneId);
        var dayBegan = new DateTimeOffset(year, month, day, 0, 0, 0, TimeSpan.FromHours(hours));
        var midnightBefore = new DateTime(year, month, day).AddDays(-1);
        var midnightAfter = new DateTime(year, month, day).AddDays(1);
        var dayBefore = new DateTimeOffset(midnightBefore, zone.GetUtcOffset(midnightBefore));
        var dayAfter = new DateTimeOffset(midnightAfter, zone.GetUtcOffset(midnightAfter));

        // The day began when the clocks were put forward, and its start is the midnight read with the offset of the day before. The day before is asked
        // a second back, not a tick: .NET puts the clocks of Santiago forward a millisecond before the midnight the zone skips.
        Assert.Equal(dayBegan, RegisterPeriod.Normalize(RegisterPeriodicity.Day, dayBegan.ToUniversalTime(), zone));
        Assert.Equal(dayBegan, RegisterPeriod.Normalize(RegisterPeriodicity.Day, dayBegan.AddHours(12), zone));
        Assert.Equal(dayBegan, RegisterPeriod.Normalize(RegisterPeriodicity.Day, dayAfter.AddTicks(-1), zone));
        Assert.Equal(dayBefore, RegisterPeriod.Normalize(RegisterPeriodicity.Day, dayBegan.AddSeconds(-1), zone));

        Assert.Equal(dayBegan, RegisterPeriod.Next(RegisterPeriodicity.Day, dayBefore, zone));
        Assert.Equal(dayAfter, RegisterPeriod.Next(RegisterPeriodicity.Day, dayBegan, zone));
    }

    [Fact]
    public void An_interval_that_starts_on_a_midnight_the_zone_skips_begins_at_the_moment_the_day_began()
    {
        // The first of October 2023 in Asuncion and Monday 22 March 2021 in Teheran are midnights the zone skips.
        var asuncion = TimeZoneInfo.FindSystemTimeZoneById("America/Asuncion");
        var tehran = TimeZoneInfo.FindSystemTimeZoneById("Asia/Tehran");
        var october = new DateTimeOffset(2023, 10, 1, 0, 0, 0, TimeSpan.FromHours(-4));
        var thatMonday = new DateTimeOffset(2021, 3, 22, 0, 0, 0, TimeSpan.FromHours(3.5));

        Assert.Equal(october, RegisterPeriod.Normalize(RegisterPeriodicity.Month, october.AddHours(12), asuncion));
        Assert.Equal(october, RegisterPeriod.Normalize(RegisterPeriodicity.Decade, october.AddHours(12), asuncion));
        Assert.Equal(october, RegisterPeriod.Normalize(RegisterPeriodicity.Quarter, october.AddHours(12), asuncion));
        Assert.Equal(thatMonday, RegisterPeriod.Normalize(RegisterPeriodicity.Week, thatMonday.AddHours(12), tehran));
    }
}
