namespace Infobase.Registers;

/// <summary>Rounding of record periods to the periodicity of their register.</summary>
public static class RegisterPeriod
{
    /// <summary>
    /// Rounds a period down to the start of the interval of the periodicity. The interval is
    /// counted in <paramref name="timeZone"/>, as 1C:Enterprise counts it in the local time of the server.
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
        return new DateTimeOffset(start, timeZone.GetUtcOffset(utc));
    }
}
