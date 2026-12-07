namespace Infobase.Registers;

/// <summary>
/// The time zone of a store as PostgreSQL keeps it: the rules of the zone, read once from the
/// server by the store. Periods are rounded in it, and the intervals of the turnover tables and
/// of the totals are counted in it, by the same rules on both sides, whatever the data of .NET
/// says of the zone. <see cref="InfobaseStore.ReadTimeZoneAsync"/> answers it.
/// </summary>
public sealed class RegisterZone
{
    // The calendar repeats every 400 years, leap years and weekdays alike. PostgreSQL extends a zone past the last transition it
    // keeps by that cycle, and the zone here does the same past its horizon. The clock of a zone east of UTC is in year 10000
    // in the last hours of year 9999, past the end of DateTime: it is read 400 years earlier too, where the days are the same.
    internal const long FourHundredYears = 146097 * TimeSpan.TicksPerDay;

    // The furthest offset from UTC a DateTimeOffset holds.
    private const long MaxOffset = 14 * TimeSpan.TicksPerHour;

    // The instants of the transitions of the zone, in UTC ticks, and the offset in effect after each of them; the first offset
    // is the one before the first transition.
    private readonly long[] _transitions;
    private readonly long[] _offsets;

    // The transitions past this instant repeat every 400 years those of the 400 years before it.
    private readonly long _horizon;

    internal RegisterZone(string name, long before, IReadOnlyList<(long At, long Offset)> transitions, long horizon)
    {
        Name = name;
        _transitions = transitions.Select(transition => transition.At).ToArray();
        _offsets = [before, .. transitions.Select(transition => transition.Offset)];
        _horizon = horizon;
    }

    /// <summary>The name of the zone as PostgreSQL knows it: the IANA id the statements of the store name it by.</summary>
    public string Name { get; }

    /// <summary>
    /// The moment a wall clock time of the zone stands for, with the offset of the zone there, as
    /// PostgreSQL reads it. A clock the zone skips, as the midnight of the day its summer time
    /// starts at midnight, stands for the moment the day began, with the offset in effect before
    /// the clocks were put forward. A clock the zone shows twice, as an hour of the day its summer
    /// time ends, stands for the later of its two moments. A moment stands with the offset of UTC
    /// where the zone's offset is one a <see cref="DateTimeOffset"/> cannot hold: before the first
    /// transition of a zone, whose clock keeps the seconds of its place; when the clocks of Alaska
    /// were further than 14 hours from UTC; or in year 10000.
    /// </summary>
    /// <param name="clock">A date and time on the clock of the zone, whatever its <see cref="DateTime.Kind"/> says.</param>
    /// <exception cref="ArgumentOutOfRangeException">
    /// The clock stands for a moment past the last one a <see cref="DateTimeOffset"/> holds, as one
    /// near the end of year 9999 does west of UTC.
    /// </exception>
    public DateTimeOffset ToMoment(DateTime clock) =>
        At(clock.Ticks)
            ?? throw new ArgumentOutOfRangeException(nameof(clock), clock, "The clock time stands for a moment past the last one a DateTimeOffset holds.");

    /// <summary>The offset of the zone at a moment, in ticks east of UTC.</summary>
    internal long OffsetAt(long utcTicks) => _offsets[OffsetIndex(utcTicks)];

    /// <summary>
    /// The clock time of a moment on the clock of the zone, in ticks, which may lie past the last
    /// clock time a <see cref="DateTime"/> holds: east of UTC the clock of the last hours of year
    /// 9999 is in year 10000.
    /// </summary>
    internal long Clock(DateTimeOffset moment) => moment.UtcTicks + OffsetAt(moment.UtcTicks);

    /// <summary>
    /// The moment a clock time of the zone stands for, with the offset of the zone at it, as
    /// PostgreSQL reads it: the offset is the one after the latest transition whose clock, read
    /// after it, is not past this one. A clock in a jump forward is in no summer time, and takes
    /// the offset from before the clocks were put forward; a clock a jump back shows twice takes
    /// the one from after. A clock before the first moment of the clock stands for that first
    /// moment. Null when the moment lies past the last one a <see cref="DateTimeOffset"/> holds.
    /// </summary>
    internal DateTimeOffset? At(long clock)
    {
        // Past the horizon the transitions repeat every 400 years: the offset is read on the clock brought back into the 400 years before it.
        var read = clock - Cycles(clock, ClockOfHorizon()) * FourHundredYears;
        var low = 0;
        var high = _transitions.Length;
        while (low < high)
        {
            var middle = low + (high - low) / 2;
            if (_transitions[middle] + _offsets[middle + 1] <= read)
            {
                low = middle + 1;
            }
            else
            {
                high = middle;
            }
        }

        var offset = _offsets[low];

        // The moment stands on the clock as it was given: brought back, it would lie 400 years before where it is.
        var instant = clock - offset;
        if (instant < 0)
        {
            // East of UTC the start of an interval on the first day of year 1 lies before the first moment a DateTimeOffset holds.
            return DateTimeOffset.MinValue;
        }

        if (instant > DateTime.MaxValue.Ticks)
        {
            return null;
        }

        // No DateTimeOffset holds a clock of year 10000, an offset further from UTC than 14 hours, as the first clocks of Alaska are, nor
        // one with seconds, as the clocks of a place are before its first transition: such a moment stands with the offset of UTC.
        var held = clock <= DateTime.MaxValue.Ticks && Math.Abs(offset) <= MaxOffset && offset % TimeSpan.TicksPerMinute == 0;
        return held ? new DateTimeOffset(clock, TimeSpan.FromTicks(offset)) : new DateTimeOffset(instant, TimeSpan.Zero);
    }

    private long ClockOfHorizon() => _horizon + OffsetAt(_horizon);

    // How many whole 400-year cycles take a clock past the horizon back into the 400 years before it.
    private static long Cycles(long clock, long horizon)
    {
        var beyond = clock - (horizon - FourHundredYears);
        return beyond > 0 ? beyond / FourHundredYears : 0;
    }

    // The offset in effect at a moment: the one after the last transition that is not after it.
    private int OffsetIndex(long utcTicks)
    {
        utcTicks -= Cycles(utcTicks, _horizon) * FourHundredYears;

        var low = 0;
        var high = _transitions.Length;
        while (low < high)
        {
            var middle = low + (high - low) / 2;
            if (_transitions[middle] <= utcTicks)
            {
                low = middle + 1;
            }
            else
            {
                high = middle;
            }
        }

        return low;
    }
}
