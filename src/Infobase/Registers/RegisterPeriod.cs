namespace Infobase.Registers;

/// <summary>Rounding of record periods to the periodicity of their register.</summary>
public static class RegisterPeriod
{
    /// <summary>
    /// Rounds a period down to the start of the interval of the periodicity. The interval is
    /// counted in <paramref name="timeZone"/>, as 1C:Enterprise counts it in the local time of the server.
    /// A start before the first moment a <see cref="DateTimeOffset"/> holds, as the first day of
    /// year 1 in a zone east of UTC, answers <see cref="DateTimeOffset.MinValue"/>.
    /// </summary>
    public static DateTimeOffset Normalize(RegisterPeriodicity periodicity, DateTimeOffset value, TimeZoneInfo timeZone)
    {
        if (periodicity == RegisterPeriodicity.NonPeriodic)
        {
            return value;
        }

        var local = TimeZoneInfo.ConvertTime(value, timeZone).DateTime;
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
        // The local clock time of the start with the offset of the zone at that moment.
        var utc = TimeZoneInfo.ConvertTimeToUtc(start, timeZone);
        var offset = timeZone.GetUtcOffset(utc);
        // East of UTC the start of an interval on the first day of year 1 lies before the first moment a DateTimeOffset holds.
        return start.Ticks < offset.Ticks ? DateTimeOffset.MinValue : new DateTimeOffset(start, offset);
    }

    /// <summary>The start of the interval that follows the one that starts at <paramref name="start"/>.</summary>
    internal static DateTimeOffset Next(RegisterPeriodicity periodicity, DateTimeOffset start, TimeZoneInfo timeZone)
    {
        var wall = TimeZoneInfo.ConvertTime(start, timeZone).DateTime;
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
        var utc = TimeZoneInfo.ConvertTimeToUtc(next, timeZone);
        return Normalize(periodicity, new DateTimeOffset(next, timeZone.GetUtcOffset(utc)), timeZone);
    }
}
