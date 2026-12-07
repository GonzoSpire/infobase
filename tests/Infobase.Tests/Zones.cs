using System.Collections.Concurrent;
using Infobase.Registers;

namespace Infobase.Tests;

/// <summary>
/// A zone for a unit test, which never connects: a fixed one, or one read by the reader of the
/// library over the data of .NET instead of PostgreSQL.
/// </summary>
internal static class Zones
{
    private static readonly ConcurrentDictionary<string, RegisterZone> Read = new(StringComparer.Ordinal);

    /// <summary>A zone which keeps one offset and never puts its clocks forward or back.</summary>
    public static RegisterZone Fixed(TimeSpan offset) =>
        new("UTC" + offset, offset.Ticks, [], new DateTimeOffset(2900, 1, 1, 0, 0, 0, TimeSpan.Zero).UtcTicks);

    /// <summary>The zone of .NET as the reader of the library reads it: once for a zone, the read being not short.</summary>
    public static RegisterZone From(TimeZoneInfo zone) =>
        Read.GetOrAdd(zone.Id, _ => ZoneReader.ReadAsync(zone.Id, new NetZone(zone), TestContext.Current.CancellationToken).GetAwaiter().GetResult());

    /// <summary>Gives a store which never connects the zone its time zone makes, as a read from PostgreSQL would.</summary>
    public static InfobaseStore WithZone(this InfobaseStore store)
    {
        store.SetZone(From(store.TimeZone));
        return store;
    }

    private sealed class NetZone(TimeZoneInfo zone) : IZoneOracle
    {
        public Task<IReadOnlyList<int>> OffsetsAtAsync(IReadOnlyCollection<long> seconds, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<int>>(seconds.Select(Offset).ToArray());

        public Task<IReadOnlyList<ZoneChange>> ChangesAsync(long from, long to, long step, CancellationToken cancellationToken)
        {
            var changes = new List<ZoneChange> { new(from, from, Offset(from), Offset(from)) };
            for (var start = from; start < to; start += step)
            {
                var end = Math.Min(start + step, to);
                var before = Offset(start);
                var after = Offset(end);
                if (before != after)
                {
                    changes.Add(new ZoneChange(start, end, before, after));
                }
            }

            return Task.FromResult<IReadOnlyList<ZoneChange>>(changes);
        }

        private int Offset(long seconds) =>
            (int)zone.GetUtcOffset(DateTimeOffset.FromUnixTimeSeconds(seconds)).TotalSeconds;
    }
}
