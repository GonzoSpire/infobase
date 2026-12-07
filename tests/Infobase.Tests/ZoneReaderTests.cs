using Infobase.Registers;
using Npgsql;

namespace Infobase.Tests;

public sealed class ZoneReaderTests
{
    private const int Hour = 3600;

    private const long Day = 24 * Hour;

    private const long FourHundredYears = 146097 * Day;

    // The reader asks about the months of the clock from its first day to the horizon, and about the days from the first change on.
    private static readonly long First = new DateTimeOffset(1, 1, 1, 0, 0, 0, TimeSpan.Zero).ToUnixTimeSeconds();

    private static readonly long Horizon = new DateTimeOffset(2900, 1, 1, 0, 0, 0, TimeSpan.Zero).ToUnixTimeSeconds();

    private static long Seconds(int year, int month, int day, int hour = 0, int minute = 0, int second = 0) =>
        new DateTimeOffset(year, month, day, hour, minute, second, TimeSpan.Zero).ToUnixTimeSeconds();

    // The last Sunday of a month, at an hour UTC.
    private static long LastSunday(int year, int month, int hour)
    {
        var last = new DateTimeOffset(year, month, DateTime.DaysInMonth(year, month), 0, 0, 0, TimeSpan.Zero);
        return last.AddDays(-(int)last.DayOfWeek).AddHours(hour).ToUnixTimeSeconds();
    }

    [Fact]
    public async Task A_zone_which_never_changed_its_offset_keeps_it_and_the_oracle_is_asked_about_the_months_of_the_clock_alone()
    {
        var oracle = new Scripted(-3 * Hour, []);

        var zone = await ZoneReader.ReadAsync("Test/Zone", oracle, TestContext.Current.CancellationToken);

        Assert.Equal("Test/Zone", zone.Name);
        Assert.Equal(new DateTimeOffset(2026, 6, 16, 3, 30, 0, TimeSpan.Zero), zone.ToMoment(new DateTime(2026, 6, 16, 0, 30, 0)));
        Assert.Equal([(First, Horizon, 30 * Day)], oracle.Asked);
    }

    [Fact]
    public async Task Every_change_is_found_to_the_second_from_the_first_one_in_the_clock()
    {
        // The mean time of a place, with its seconds, before the first change; then two changes four days apart, which the months before
        // the first of them do not see; then the summer time of every year, put forward on the last Sunday of March and back on the last
        // Sunday of October, at one in the morning UTC.
        var changes = new List<(long At, int Offset)>
        {
            (Seconds(1890, 1, 1, 3, 52, 48), -4 * Hour),
            (Seconds(1900, 6, 1), -3 * Hour),
            (Seconds(1900, 6, 5), -4 * Hour),
        };
        for (var year = 1950; year < 2900; year++)
        {
            changes.Add((LastSunday(year, 3, 1), -3 * Hour));
            changes.Add((LastSunday(year, 10, 1), -4 * Hour));
        }

        var zone = await ZoneReader.ReadAsync("Test/Zone", new Scripted(-13968, [.. changes]), TestContext.Current.CancellationToken);

        int Offset(int year, int month, int day, int hour = 0, int minute = 0, int second = 0) =>
            (int)(zone.OffsetAt(DateTimeOffset.FromUnixTimeSeconds(Seconds(year, month, day, hour, minute, second)).UtcTicks) / TimeSpan.TicksPerSecond);

        Assert.Equal(-13968, Offset(1890, 1, 1, 3, 52, 47));
        Assert.Equal(-4 * Hour, Offset(1890, 1, 1, 3, 52, 48));
        Assert.Equal(-4 * Hour, Offset(1900, 5, 31, 23, 59, 59));
        Assert.Equal(-3 * Hour, Offset(1900, 6, 1));
        Assert.Equal(-3 * Hour, Offset(1900, 6, 4, 23, 59, 59));
        Assert.Equal(-4 * Hour, Offset(1900, 6, 5));
        Assert.Equal(-4 * Hour, Offset(2026, 3, 29, 0, 59, 59));
        Assert.Equal(-3 * Hour, Offset(2026, 3, 29, 1));
        Assert.Equal(-3 * Hour, Offset(2026, 10, 25, 0, 59, 59));
        Assert.Equal(-4 * Hour, Offset(2026, 10, 25, 1));
        Assert.Equal(new DateTimeOffset(2026, 6, 16, 3, 30, 0, TimeSpan.Zero), zone.ToMoment(new DateTime(2026, 6, 16, 0, 30, 0)));
    }

    [Fact]
    public async Task A_zone_whose_rules_change_past_the_horizon_is_read_on_until_they_repeat()
    {
        // Summer time at UTC-3 from 1950 to 2600, none from 2601 to 3099, and at UTC-2 from 3100 on. Past the horizon a zone is read by
        // the 400-year calendar only where the 800 years before it repeat every 400 years: here they do so from 3300 to 4100 alone, and
        // the zone is read on by 400 years, three times.
        var changes = new List<(long At, int Offset)>();
        for (var year = 1950; year <= 2600; year++)
        {
            changes.Add((LastSunday(year, 3, 1), -3 * Hour));
            changes.Add((LastSunday(year, 10, 1), -4 * Hour));
        }

        for (var year = 3100; year < 4100; year++)
        {
            changes.Add((LastSunday(year, 3, 1), -2 * Hour));
            changes.Add((LastSunday(year, 10, 1), -4 * Hour));
        }

        var oracle = new Scripted(-4 * Hour, [.. changes]);
        var zone = await ZoneReader.ReadAsync("Test/Zone", oracle, TestContext.Current.CancellationToken);

        int Offset(int year, int month, int day) =>
            (int)(zone.OffsetAt(DateTimeOffset.FromUnixTimeSeconds(Seconds(year, month, day)).UtcTicks) / TimeSpan.TicksPerSecond);

        Assert.Equal(-3 * Hour, Offset(2600, 6, 16));
        Assert.Equal(-4 * Hour, Offset(2900, 6, 16));
        Assert.Equal(-2 * Hour, Offset(3100, 6, 16));
        Assert.Equal(-2 * Hour, Offset(3900, 6, 16));
        Assert.Equal(-4 * Hour, Offset(3900, 1, 16));
        Assert.Equal(new DateTimeOffset(3900, 6, 16, 2, 0, 0, TimeSpan.Zero), zone.ToMoment(new DateTime(3900, 6, 16)));

        // Past 4100 the zone answers by the years from 3700, and the days were read from the horizon on, three times.
        Assert.Equal(-2 * Hour, Offset(4500, 6, 16));
        Assert.Equal(
            new[] { Horizon, Horizon + FourHundredYears, Horizon + 2 * FourHundredYears },
            oracle.Asked.Where(ask => ask.Step == Day && ask.From >= Horizon).Select(ask => ask.From).ToArray());
    }

    [Fact]
    public async Task A_zone_PostgreSQL_does_not_know_is_refused_by_its_name_and_no_other_failure_is()
    {
        var cancellationToken = TestContext.Current.CancellationToken;

        var unknown = new PostgresException("time zone \"Infobase/Nowhere\" not recognized", "ERROR", "ERROR", PostgresErrorCodes.InvalidParameterValue);
        var refusal = await Assert.ThrowsAsync<NotSupportedException>(
            () => ZoneReader.ReadAsync("Infobase/Nowhere", new Refusing(unknown), cancellationToken));

        Assert.Equal("The time zone 'Infobase/Nowhere' is not known to PostgreSQL, which the store reads the rules of its zone from.", refusal.Message);
        Assert.Same(unknown, refusal.InnerException);

        var outage = new PostgresException("terminating connection due to administrator command", "FATAL", "FATAL", PostgresErrorCodes.AdminShutdown);
        Assert.Same(outage, await Assert.ThrowsAsync<PostgresException>(() => ZoneReader.ReadAsync("Test/Zone", new Refusing(outage), cancellationToken)));
    }

    /// <summary>
    /// A zone as an oracle answers it from its transitions: the offset is the one after the last transition that is not after an instant,
    /// as it is in a file of tzdata.
    /// </summary>
    private sealed class Scripted(int before, (long At, int Offset)[] transitions) : IZoneOracle
    {
        private readonly long[] _instants = transitions.Select(transition => transition.At).ToArray();

        /// <summary>Every range the oracle was asked about, in the order asked.</summary>
        public List<(long From, long To, long Step)> Asked { get; } = [];

        public Task<IReadOnlyList<int>> OffsetsAtAsync(IReadOnlyCollection<long> seconds, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<int>>(seconds.Select(Offset).ToArray());

        public Task<IReadOnlyList<ZoneChange>> ChangesAsync(long from, long to, long step, CancellationToken cancellationToken)
        {
            Asked.Add((from, to, step));
            var changes = new List<ZoneChange> { new(from, from, Offset(from), Offset(from)) };
            for (var start = from; start < to; start += step)
            {
                var end = Math.Min(start + step, to);
                if (Offset(start) != Offset(end))
                {
                    changes.Add(new ZoneChange(start, end, Offset(start), Offset(end)));
                }
            }

            return Task.FromResult<IReadOnlyList<ZoneChange>>(changes);
        }

        private int Offset(long second)
        {
            var index = Array.BinarySearch(_instants, second);
            if (index < 0)
            {
                index = ~index - 1;
            }

            return index < 0 ? before : transitions[index].Offset;
        }
    }

    /// <summary>An oracle which fails as PostgreSQL did.</summary>
    private sealed class Refusing(PostgresException exception) : IZoneOracle
    {
        public Task<IReadOnlyList<int>> OffsetsAtAsync(IReadOnlyCollection<long> seconds, CancellationToken cancellationToken) =>
            throw exception;

        public Task<IReadOnlyList<ZoneChange>> ChangesAsync(long from, long to, long step, CancellationToken cancellationToken) =>
            throw exception;
    }
}
