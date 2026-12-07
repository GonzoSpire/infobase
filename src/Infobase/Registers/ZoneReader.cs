using Npgsql;

namespace Infobase.Registers;

/// <summary>
/// The offset of a time zone at instants, in seconds of the Unix epoch east of UTC: what the
/// transitions of the zone are read from. PostgreSQL answers them for the zone of the store.
/// </summary>
internal interface IZoneOracle
{
    /// <summary>The offset of the zone at every instant given, in the order given.</summary>
    Task<IReadOnlyList<int>> OffsetsAtAsync(IReadOnlyCollection<long> seconds, CancellationToken cancellationToken);

    /// <summary>
    /// Every window of a range, from <paramref name="from"/> to <paramref name="to"/> cut in
    /// steps of <paramref name="step"/> seconds, at the ends of which the offset of the zone
    /// differs, with the offset at both ends; and first of all the start of the range itself,
    /// with its offset twice.
    /// </summary>
    Task<IReadOnlyList<ZoneChange>> ChangesAsync(long from, long to, long step, CancellationToken cancellationToken);
}

/// <summary>
/// A window at the ends of which the offset of a zone differs: a transition of the zone lies in it.
/// </summary>
internal readonly record struct ZoneChange(long From, long At, int Before, int Offset);

/// <summary>A window which holds a transition, narrowed to the second by halving.</summary>
internal readonly record struct ZoneBracket(long From, long To, int Before, int After);

/// <summary>Reads the transitions of a time zone from the offsets an oracle answers for it.</summary>
internal static class ZoneReader
{
    private const long Day = 24 * 60 * 60;
    private const long Month = 30 * Day;
    private const long FourHundredYears = 146097 * Day;

    // The transitions are read from the first day of year 1 to this horizon. Past the transitions a zone keeps PostgreSQL answers by
    // the calendar, which repeats every 400 years, as the localsub of its source does: the transitions of the 400 years before the
    // horizon are those of every year after it. A zone which does not repeat there yet is read 400 years further on, until it does.
    private static readonly long Horizon = Seconds(new DateTimeOffset(2900, 1, 1, 0, 0, 0, TimeSpan.Zero));

    private static readonly long First = Seconds(new DateTimeOffset(1, 1, 1, 0, 0, 0, TimeSpan.Zero));

    private static readonly long EndOfClock = Seconds(new DateTimeOffset(9999, 12, 31, 0, 0, 0, TimeSpan.Zero));

    /// <summary>
    /// The zone as its transitions make it: the offset before the first of them, every transition
    /// to the second, and the horizon past which they repeat. A zone which never changed its
    /// offset keeps one.
    /// </summary>
    /// <exception cref="NotSupportedException">PostgreSQL does not know the time zone.</exception>
    public static async Task<RegisterZone> ReadAsync(string name, IZoneOracle oracle, CancellationToken cancellationToken)
    {
        try
        {
            return await ReadTransitionsAsync(name, oracle, cancellationToken);
        }
        catch (PostgresException exception) when (exception.SqlState == PostgresErrorCodes.InvalidParameterValue)
        {
            // PostgreSQL knows a zone by its name alone, and refuses a name it does not know as a parameter outside its rules.
            throw new NotSupportedException($"The time zone '{name}' is not known to PostgreSQL, which the store reads the rules of its zone from.", exception);
        }
    }

    private static async Task<RegisterZone> ReadTransitionsAsync(string name, IZoneOracle oracle, CancellationToken cancellationToken)
    {
        // Where the history of the zone begins: the first month, from the first day of year 1, at the ends of which the offset
        // differs. A zone keeps its first offset up to its first transition, and the one it takes there for two months at the
        // least: the shortest span from a first transition to the one after it is 59 days, of Palmer in 1965.
        var months = await oracle.ChangesAsync(First, Horizon, Month, cancellationToken);
        var before = Duration(months[0].Offset);
        if (months.Count == 1)
        {
            return new RegisterZone(name, before, [], Ticks(Horizon));
        }

        var from = months[1].From;
        var to = Horizon;
        var transitions = new List<(long At, long Offset)>();
        while (true)
        {
            // A window of a day holds one transition, at the most: no two transitions of the data of PostgreSQL are nearer each
            // other than three days and 23 hours, at Freetown in 1939.
            var days = await oracle.ChangesAsync(from, to, Day, cancellationToken);
            await HalveAsync(oracle, days, transitions, cancellationToken);
            if (Repeats(transitions, to) || to == EndOfClock)
            {
                return new RegisterZone(name, before, transitions, Ticks(to));
            }

            from = to;
            to = Math.Min(to + FourHundredYears, EndOfClock);
        }
    }

    // Every window which holds a transition is halved until a second is left: the transition is its end, with the offset read there.
    private static async Task HalveAsync(
        IZoneOracle oracle,
        IReadOnlyList<ZoneChange> changes,
        List<(long At, long Offset)> transitions,
        CancellationToken cancellationToken)
    {
        var open = changes.Skip(1).Select(change => new ZoneBracket(change.From, change.At, change.Before, change.Offset)).ToList();
        while (open.Count > 0)
        {
            var middles = open.Select(bracket => bracket.From + (bracket.To - bracket.From) / 2).ToArray();
            var offsets = await oracle.OffsetsAtAsync(middles, cancellationToken);
            var next = new List<ZoneBracket>(open.Count);
            for (var index = 0; index < open.Count; index++)
            {
                var bracket = open[index];
                bracket = offsets[index] == bracket.Before
                    ? bracket with { From = middles[index] }
                    : bracket with { To = middles[index], After = offsets[index] };

                if (bracket.To - bracket.From > 1)
                {
                    next.Add(bracket);
                }
                else
                {
                    transitions.Add((Ticks(bracket.To), Duration(bracket.After)));
                }
            }

            open = next;
        }

        transitions.Sort((left, right) => left.At.CompareTo(right.At));
    }

    // Whether the transitions of the last 400 years before the horizon repeat those of the 400 years before them, one for one:
    // past the horizon they repeat so forever.
    private static bool Repeats(List<(long At, long Offset)> transitions, long horizon)
    {
        var cycle = Duration(FourHundredYears);
        var before = Ticks(horizon);
        foreach (var transition in transitions)
        {
            if (transition.At <= before - 2 * cycle)
            {
                continue;
            }

            var partner = transition.At + (transition.At > before - cycle ? -cycle : cycle);
            if (transitions.BinarySearch((partner, transition.Offset)) < 0)
            {
                return false;
            }
        }

        return true;
    }

    // The oracle speaks in seconds of the Unix epoch, and the zone in ticks of the clock, which start on the first day of year 1:
    // an instant is turned by the first moment of year 1, an offset and a span of years count the same in both.
    private static long Seconds(DateTimeOffset moment) => moment.ToUnixTimeSeconds();

    private static long Ticks(long seconds) => DateTimeOffset.FromUnixTimeSeconds(seconds).UtcTicks;

    private static long Duration(long seconds) => seconds * TimeSpan.TicksPerSecond;
}
