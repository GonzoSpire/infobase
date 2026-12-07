using Infobase.Registers;

namespace Infobase.Tests;

public sealed class RegisterZoneTests
{
    private const long Hour = TimeSpan.TicksPerHour;

    // The horizon the transitions of a zone are read to.
    private static readonly long Horizon = new DateTimeOffset(2900, 1, 1, 0, 0, 0, TimeSpan.Zero).UtcTicks;

    private static long Ticks(int year, int month, int day, int hour = 0, int minute = 0, int second = 0) =>
        new DateTimeOffset(year, month, day, hour, minute, second, TimeSpan.Zero).UtcTicks;

    private static RegisterZone Zone(long before, params (long At, long Offset)[] transitions) => new("Test/Zone", before, transitions, Horizon);

    // The last Sunday of a month, at an hour UTC.
    private static long LastSunday(int year, int month, int hour)
    {
        var last = new DateTime(year, month, DateTime.DaysInMonth(year, month));
        return new DateTimeOffset(last.AddDays(-(int)last.DayOfWeek).AddHours(hour), TimeSpan.Zero).UtcTicks;
    }

    [Fact]
    public void The_offset_at_a_moment_is_the_one_after_the_latest_transition_that_is_not_after_it()
    {
        var zone = Zone(Hour, (Ticks(2026, 3, 29, 1), 2 * Hour), (Ticks(2026, 10, 25, 1), Hour));

        Assert.Equal(Hour, zone.OffsetAt(Ticks(1900, 1, 1)));
        Assert.Equal(Hour, zone.OffsetAt(Ticks(2026, 3, 29, 1) - 1));
        Assert.Equal(2 * Hour, zone.OffsetAt(Ticks(2026, 3, 29, 1)));
        Assert.Equal(2 * Hour, zone.OffsetAt(Ticks(2026, 10, 25, 1) - 1));
        Assert.Equal(Hour, zone.OffsetAt(Ticks(2026, 10, 25, 1)));
        Assert.Equal(Hour, zone.OffsetAt(Ticks(2027, 1, 1)));
    }

    [Fact]
    public void A_clock_the_zone_skips_stands_for_a_moment_before_the_clocks_were_put_forward_and_one_it_shows_twice_for_the_later()
    {
        // As in Berlin in 2026: the clocks go forward at one in the morning UTC on 29 March, and back at one on 25 October.
        var berlin = Zone(Hour, (Ticks(2026, 3, 29, 1), 2 * Hour), (Ticks(2026, 10, 25, 1), Hour));

        // Half past two that night in March is on no clock: it stands for half past one, read by the offset before the change.
        Assert.Equal(new DateTimeOffset(2026, 3, 29, 1, 30, 0, TimeSpan.Zero), berlin.ToMoment(new DateTime(2026, 3, 29, 2, 30, 0)));

        // Half past two on 25 October shows twice: it stands for the later of its two moments, read by the offset after the change.
        Assert.Equal(new DateTimeOffset(2026, 10, 25, 2, 30, 0, TimeSpan.FromHours(1)), berlin.ToMoment(new DateTime(2026, 10, 25, 2, 30, 0)));
    }

    [Fact]
    public void A_clock_before_the_first_moment_of_the_clock_stands_for_that_moment()
    {
        // East of UTC the first day of year 1 starts before the first moment a DateTimeOffset holds.
        var east = Zone(9 * Hour);

        Assert.Equal(DateTimeOffset.MinValue, east.ToMoment(new DateTime(1, 1, 1)));
        Assert.Equal(new DateTimeOffset(1, 1, 1, 9, 0, 0, TimeSpan.FromHours(9)), east.ToMoment(new DateTime(1, 1, 1, 9, 0, 0)));
    }

    [Fact]
    public void A_clock_whose_moment_lies_past_the_last_one_of_the_clock_stands_for_none()
    {
        // West of UTC the end of the last day of year 9999 on the clock is year 10000 in UTC, past the last moment a DateTimeOffset holds;
        // east of UTC the last clock of the year stands for a moment of its afternoon in UTC.
        var west = Zone(-9 * Hour);
        var east = Zone(9 * Hour);
        var halfPastEleven = new DateTime(9999, 12, 31, 23, 30, 0);

        Assert.Throws<ArgumentOutOfRangeException>(() => west.ToMoment(halfPastEleven));
        Assert.Equal(new DateTimeOffset(9999, 12, 31, 14, 30, 0, TimeSpan.FromHours(-9)), west.ToMoment(new DateTime(9999, 12, 31, 14, 30, 0)));
        Assert.Equal(new DateTimeOffset(halfPastEleven, TimeSpan.FromHours(9)), east.ToMoment(halfPastEleven));
    }

    [Fact]
    public void A_moment_whose_offset_a_DateTimeOffset_cannot_hold_stands_with_the_offset_of_UTC()
    {
        // Before its first transition the clock of a place keeps the seconds of its longitude, as the mean time of Asuncion at 3:52:48 west of
        // Greenwich; and the first clocks of Alaska stood 14 hours and 24 seconds east of UTC. A DateTimeOffset holds neither.
        var asuncion = Zone(TimeSpan.FromSeconds(-13968).Ticks, (Ticks(1890, 1, 1, 3, 52, 48), -4 * Hour));
        var alaska = Zone(14 * Hour + 24 * TimeSpan.TicksPerSecond, (Ticks(1867, 10, 19, 15, 30), -10 * Hour));

        Assert.Equal(new DateTimeOffset(1850, 6, 16, 6, 22, 48, TimeSpan.Zero), asuncion.ToMoment(new DateTime(1850, 6, 16, 2, 30, 0)));
        Assert.Equal(new DateTimeOffset(1859, 12, 31, 21, 59, 36, TimeSpan.Zero), alaska.ToMoment(new DateTime(1860, 1, 1, 12, 0, 0)));

        // From the first transition on the offsets are of whole minutes, and a moment stands on the clock of the zone.
        Assert.Equal(new DateTimeOffset(1890, 1, 1, 0, 0, 0, TimeSpan.FromHours(-4)), asuncion.ToMoment(new DateTime(1890, 1, 1)));
    }

    [Fact]
    public void Past_the_horizon_the_transitions_repeat_every_400_years()
    {
        // In the last 400 years before the horizon the clocks go forward on the last Sunday of March and back on the last Sunday of October,
        // at one in the morning UTC. Past the horizon they do so in every year: the calendar repeats every 400 years, and PostgreSQL
        // answers a zone past its last transition by it.
        var transitions = new List<(long At, long Offset)>();
        for (var year = 2500; year < 2900; year++)
        {
            transitions.Add((LastSunday(year, 3, 1), 2 * Hour));
            transitions.Add((LastSunday(year, 10, 1), Hour));
        }

        var zone = new RegisterZone("Test/Zone", Hour, transitions, Horizon);
        var march = LastSunday(3500, 3, 1);
        var october = LastSunday(9900, 10, 1);

        // The moment the clocks change, and the second before it.
        Assert.Equal(Hour, zone.OffsetAt(march - 1));
        Assert.Equal(2 * Hour, zone.OffsetAt(march));
        Assert.Equal(2 * Hour, zone.OffsetAt(october - 1));
        Assert.Equal(Hour, zone.OffsetAt(october));
        Assert.Equal(2 * Hour, zone.OffsetAt(Ticks(3500, 6, 16, 3)));
        Assert.Equal(Hour, zone.OffsetAt(Ticks(9900, 1, 1)));

        // The clock of those years reads by the same transitions, and its moments stand where the years are: half past two that Sunday in
        // March is on no clock, and stands for half past one; the midnight of the 16th of June is the evening of the 15th in summer time.
        var change = new DateTimeOffset(march, TimeSpan.Zero);
        Assert.Equal(change.AddMinutes(30), zone.ToMoment(change.AddHours(1.5).DateTime));
        Assert.Equal(new DateTimeOffset(3500, 6, 15, 22, 0, 0, TimeSpan.Zero), zone.ToMoment(new DateTime(3500, 6, 16)));
    }
}
