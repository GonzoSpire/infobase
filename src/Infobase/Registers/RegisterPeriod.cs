namespace Infobase.Registers;

/// <summary>Rounding of record periods to the periodicity of their register.</summary>
public static class RegisterPeriod
{
    // From a clock time of year 9999 on, adding an interval would carry a DateTime past its end.
    private static readonly long LastYear = new DateTime(9999, 1, 1).Ticks;

    /// <summary>
    /// Rounds a period down to the start of the interval of the periodicity. The interval is
    /// counted in <paramref name="zone"/>, the time zone of the store as PostgreSQL keeps it, as
    /// 1C:Enterprise counts it in the local time of the server. A start before the first moment a
    /// <see cref="DateTimeOffset"/> holds, as the first day of year 1 in a zone east of UTC,
    /// answers <see cref="DateTimeOffset.MinValue"/>. A start whose clock time lies in year 10000,
    /// as the last hours of year 9999 do east of UTC, answers the moment it stands for with the
    /// offset of UTC: no <see cref="DateTimeOffset"/> holds a clock of year 10000. A clock time
    /// the zone skips, as the midnight of the day its summer time starts at midnight, stands for
    /// the moment the interval began: it is read with the offset in effect before the clocks were
    /// put forward, as PostgreSQL reads it.
    /// </summary>
    public static DateTimeOffset Normalize(RegisterPeriodicity periodicity, DateTimeOffset value, RegisterZone zone)
    {
        if (periodicity == RegisterPeriodicity.NonPeriodic)
        {
            return value;
        }

        // A start of interval is never after its period, so its moment lies on the clock.
        return zone.At(Start(periodicity, zone.Clock(value)))
            ?? throw new InvalidOperationException("The start of an interval of a period lies after the last moment of the clock.");
    }

    /// <summary>
    /// The start of the interval that follows the one that starts at <paramref name="start"/>, or
    /// null when no interval of the clock follows it: the last interval whose start a
    /// <see cref="DateTimeOffset"/> holds has none after it.
    /// </summary>
    internal static DateTimeOffset? Next(RegisterPeriodicity periodicity, DateTimeOffset start, RegisterZone zone)
    {
        var clock = zone.Clock(start);
        var later = clock >= LastYear ? RegisterZone.FourHundredYears : 0;
        var wall = new DateTime(Math.Max(clock - later, 0), DateTimeKind.Unspecified);
        var next = periodicity switch
        {
            RegisterPeriodicity.Day => wall.AddDays(1),
            RegisterPeriodicity.Week => wall.AddDays(7),
            // A decade is not ten days: the third one runs to the end of the month.
            RegisterPeriodicity.Decade => wall.Day < 11 ? wall.AddDays(21 - wall.Day) : new DateTime(wall.Year, wall.Month, 1).AddMonths(1),
            RegisterPeriodicity.Month => wall.AddMonths(1),
            RegisterPeriodicity.Quarter => wall.AddMonths(3),
            RegisterPeriodicity.HalfYear => wall.AddMonths(6),
            RegisterPeriodicity.Year => wall.AddYears(1),
            _ => throw new ArgumentOutOfRangeException(nameof(periodicity), periodicity, "A totals table has no such periodicity."),
        };
        return zone.At(Start(periodicity, next.Ticks + later));
    }

    /// <summary>
    /// The clock time, as a parameter takes it, of the start of the interval of a periodicity that
    /// holds a moment on the clock of a time zone. No <see cref="DateTime"/> holds a clock of year
    /// 10000, which the last hours of year 9999 are east of UTC: the start of the interval that
    /// holds the last clock time of year 9999 is answered, and the interval of the moment follows it.
    /// </summary>
    internal static DateTime Bucket(RegisterPeriodicity periodicity, DateTimeOffset moment, RegisterZone zone) =>
        new(Start(periodicity, Math.Min(zone.Clock(moment), DateTime.MaxValue.Ticks)), DateTimeKind.Unspecified);

    /// <summary>The start of the interval of a periodicity on a clock, in ticks. It is never after the clock itself.</summary>
    private static long Start(RegisterPeriodicity periodicity, long clock)
    {
        var later = clock > DateTime.MaxValue.Ticks ? RegisterZone.FourHundredYears : 0;
        var local = new DateTime(Math.Max(clock - later, 0), DateTimeKind.Unspecified);
        var start = periodicity switch
        {
            RegisterPeriodicity.Second => new DateTime(local.Year, local.Month, local.Day, local.Hour, local.Minute, local.Second),
            RegisterPeriodicity.Day => local.Date,
            RegisterPeriodicity.Week => local.Date.AddDays(-((int)local.DayOfWeek + 6) % 7),
            RegisterPeriodicity.Decade => local.Date.AddDays(Math.Min((local.Day - 1) / 10, 2) * 10 + 1 - local.Day),
            RegisterPeriodicity.Month => new DateTime(local.Year, local.Month, 1),
            RegisterPeriodicity.Quarter => new DateTime(local.Year, (local.Month - 1) / 3 * 3 + 1, 1),
            RegisterPeriodicity.HalfYear => new DateTime(local.Year, local.Month <= 6 ? 1 : 7, 1),
            RegisterPeriodicity.Year => new DateTime(local.Year, 1, 1),
            _ => throw new ArgumentOutOfRangeException(nameof(periodicity), periodicity, "Unknown periodicity."),
        };
        return start.Ticks + later;
    }
}
