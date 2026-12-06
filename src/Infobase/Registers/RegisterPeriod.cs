namespace Infobase.Registers;

/// <summary>Rounding of record periods to the periodicity of their register.</summary>
public static class RegisterPeriod
{
    // The calendar repeats every 400 years, leap years and weekdays alike. The clock of a zone east of UTC is in year 10000
    // in the last hours of year 9999, past the end of DateTime: it is counted 400 years earlier, where the days are the same.
    private const long FourHundredYears = 146097 * TimeSpan.TicksPerDay;

    // From a clock time of year 9999 on, adding an interval would carry a DateTime past its end.
    private static readonly long LastYear = new DateTime(9999, 1, 1).Ticks;

    /// <summary>
    /// Rounds a period down to the start of the interval of the periodicity. The interval is
    /// counted in <paramref name="timeZone"/>, as 1C:Enterprise counts it in the local time of the server.
    /// A start before the first moment a <see cref="DateTimeOffset"/> holds, as the first day of
    /// year 1 in a zone east of UTC, answers <see cref="DateTimeOffset.MinValue"/>. A start whose
    /// clock time lies in year 10000, as the last hours of year 9999 do east of UTC, answers the
    /// moment it stands for with the offset of UTC: no <see cref="DateTimeOffset"/> holds a clock
    /// of year 10000. A clock time the zone skips, as the midnight of the day its summer time
    /// starts at midnight, stands for the moment the interval began: it is read with the offset in
    /// effect before the clocks were put forward, as PostgreSQL reads it.
    /// </summary>
    public static DateTimeOffset Normalize(RegisterPeriodicity periodicity, DateTimeOffset value, TimeZoneInfo timeZone)
    {
        if (periodicity == RegisterPeriodicity.NonPeriodic)
        {
            return value;
        }

        // A start of interval is never after its period, so its moment lies on the clock.
        return At(Start(periodicity, Clock(value, timeZone)), timeZone)
            ?? throw new InvalidOperationException("The start of an interval of a period lies after the last moment of the clock.");
    }

    /// <summary>
    /// The start of the interval that follows the one that starts at <paramref name="start"/>, or
    /// null when no interval of the clock follows it: the last interval whose start a
    /// <see cref="DateTimeOffset"/> holds has none after it.
    /// </summary>
    internal static DateTimeOffset? Next(RegisterPeriodicity periodicity, DateTimeOffset start, TimeZoneInfo timeZone)
    {
        var clock = Clock(start, timeZone);
        var later = clock >= LastYear ? FourHundredYears : 0;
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
        return At(Start(periodicity, next.Ticks + later), timeZone);
    }

    /// <summary>
    /// The clock time, as a parameter takes it, of the start of the interval of a periodicity that
    /// holds a moment on the clock of a time zone. No <see cref="DateTime"/> holds a clock of year
    /// 10000, which the last hours of year 9999 are east of UTC: the start of the interval that
    /// holds the last clock time of year 9999 is answered, and the interval of the moment follows it.
    /// </summary>
    internal static DateTime Bucket(RegisterPeriodicity periodicity, DateTimeOffset moment, TimeZoneInfo timeZone) =>
        new(Start(periodicity, Math.Min(Clock(moment, timeZone), DateTime.MaxValue.Ticks)), DateTimeKind.Unspecified);

    /// <summary>The start of the interval of a periodicity on a clock, in ticks. It is never after the clock itself.</summary>
    private static long Start(RegisterPeriodicity periodicity, long clock)
    {
        var later = clock > DateTime.MaxValue.Ticks ? FourHundredYears : 0;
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

    /// <summary>
    /// The clock time of a moment on the clock of a time zone, in ticks. It is counted here and
    /// not by <see cref="TimeZoneInfo.ConvertTime(DateTimeOffset, TimeZoneInfo)"/>, which ends at
    /// the last clock time a <see cref="DateTime"/> holds: east of UTC the clock of the last hours
    /// of year 9999 is in year 10000.
    /// </summary>
    private static long Clock(DateTimeOffset moment, TimeZoneInfo timeZone) => moment.UtcTicks + timeZone.GetUtcOffset(moment).Ticks;

    /// <summary>
    /// The moment a clock time of a time zone stands for, with the offset of the zone at it. A
    /// clock before the first moment of the clock stands for that first moment. Null when the
    /// moment lies past the last one a <see cref="DateTimeOffset"/> holds.
    /// </summary>
    private static DateTimeOffset? At(long clock, TimeZoneInfo timeZone)
    {
        // The calendar being the same 400 years on, the offset of the zone at a clock past the end of DateTime is read 400 years earlier.
        var later = clock > DateTime.MaxValue.Ticks ? FourHundredYears : 0;
        var wall = new DateTime(clock - later, DateTimeKind.Unspecified);

        // A clock the zone skips, as the midnight of the day its summer time starts at midnight, stands for the moment the interval began:
        // it is read with the offset in effect before the clocks were put forward, as PostgreSQL reads it. An invalid clock is in no
        // summer time, and GetUtcOffset answers that offset for it.
        var offset = timeZone.IsInvalidTime(wall)
            ? timeZone.GetUtcOffset(wall)
            : timeZone.GetUtcOffset(TimeZoneInfo.ConvertTimeToUtc(wall, timeZone));
        var instant = clock - offset.Ticks;
        if (instant < 0)
        {
            // East of UTC the start of an interval on the first day of year 1 lies before the first moment a DateTimeOffset holds.
            return DateTimeOffset.MinValue;
        }

        if (instant > DateTime.MaxValue.Ticks)
        {
            return null;
        }

        // No DateTime holds a clock of year 10000: its moment stands with the offset of UTC.
        return later != 0 ? new DateTimeOffset(instant, TimeSpan.Zero) : new DateTimeOffset(clock, offset);
    }
}
