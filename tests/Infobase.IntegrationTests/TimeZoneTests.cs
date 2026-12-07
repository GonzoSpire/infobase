using Infobase.IntegrationTests.Support;
using Infobase.Registers;
using Infobase.Tests.Samples;
using Npgsql;
using Xunit;

namespace Infobase.IntegrationTests;

// The time zone of a store is the one PostgreSQL keeps: its rules are read from the server, once, by the first session which rounds a period.
[Collection(PostgresFixture.CollectionName)]
public sealed class TimeZoneTests(PostgresFixture fixture)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_zone_of_the_store_answers_the_clock_that_PostgreSQL_reads()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        // Paraguay stopped putting its clocks back: PostgreSQL 18 keeps Asuncion at UTC-3 from the 15th of October 2024 on, where the ICU of
        // a machine which knows nothing of that reads UTC-4 every southern winter. Half past midnight on the 16th of June 2026 is half past
        // three UTC, and not half past four.
        await using var store = fixture.CreateStore(timeZone: TimeZoneInfo.FindSystemTimeZoneById("America/Asuncion"));

        var zone = await store.ReadTimeZoneAsync(Ct);

        Assert.Equal("America/Asuncion", zone.Name);
        Assert.Equal(new DateTimeOffset(2026, 6, 16, 3, 30, 0, TimeSpan.Zero), zone.ToMoment(new DateTime(2026, 6, 16, 0, 30, 0)));

        // Before that the clocks went back every winter, and the zone has not forgotten it.
        Assert.Equal(new DateTimeOffset(2024, 6, 1, 4, 0, 0, TimeSpan.Zero), zone.ToMoment(new DateTime(2024, 6, 1)));
    }

    [Fact]
    public async Task Every_clock_of_the_zone_stands_for_the_moment_that_PostgreSQL_reads_in_it()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        // The quarters of the hours about the midnight of every day of three years, where the clocks are put forward and back. A clock
        // of an hour a zone skips stands for a moment by the offset before the change, a clock of one it repeats by the offset after
        // it: the zone reads both as PostgreSQL does. Asuncion changes its clocks at midnight, Cairo at midnight too, and Chatham at a
        // quarter to three, in offsets of so many hours and three quarters.
        foreach (var id in new[] { "America/Asuncion", "Africa/Cairo", "Pacific/Chatham" })
        {
            await using var store = fixture.CreateStore(timeZone: TimeZoneInfo.FindSystemTimeZoneById(id));
            await using var session = await store.OpenSessionAsync(Ct);
            var clocks = new List<DateTime>();
            for (var day = new DateTime(2024, 1, 1); day < new DateTime(2027, 1, 1); day = day.AddDays(1))
            {
                clocks.Add(day.AddHours(23));
                foreach (var hour in new[] { 0, 1, 2, 3, 4 })
                {
                    foreach (var quarter in new[] { 0, 15, 30, 45 })
                    {
                        clocks.Add(day.AddHours(hour).AddMinutes(quarter));
                    }
                }
            }

            var moments = await MomentsAsync(session, id, [.. clocks]);

            Assert.Equal(clocks.Select(clock => store.Zone.ToMoment(clock).ToUnixTimeSeconds()).ToArray(), moments);
        }
    }

    [Fact]
    public async Task The_years_past_the_transitions_of_the_zone_are_answered_as_PostgreSQL_answers_them()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        // The transitions are read to the year 2900. Past it the zone answers by the calendar of 400 years, as PostgreSQL does: the
        // clocks of Berlin go forward on the last Sunday of March and back on the last Sunday of October in the years 3500 and 9900 too.
        const string id = "Europe/Berlin";
        await using var store = fixture.CreateStore(timeZone: TimeZoneInfo.FindSystemTimeZoneById(id));
        await using var session = await store.OpenSessionAsync(Ct);
        var horizon = new DateTimeOffset(2900, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var instants = new List<long>();
        for (var second = horizon.ToUnixTimeSeconds(); second < DateTimeOffset.MaxValue.ToUnixTimeSeconds(); second += 400 * 24 * 60 * 60)
        {
            instants.Add(second);
        }

        foreach (var year in new[] { 3500, 3900, 9900 })
        {
            foreach (var month in new[] { 3, 10 })
            {
                var last = new DateTimeOffset(year, month, DateTime.DaysInMonth(year, month), 0, 0, 0, TimeSpan.Zero);
                var sunday = last.AddDays(-(int)last.DayOfWeek);
                for (var hour = -24; hour < 48; hour++)
                {
                    instants.Add(sunday.AddHours(hour).ToUnixTimeSeconds());
                }
            }
        }

        // The offset as PostgreSQL counts it: the seconds of the clock of the instant less the seconds of the instant.
        var rows = await session.QueryAsync<OffsetRow>(new SqlStatement(
            """
            SELECT "source"."at" AS "at", CAST(EXTRACT(EPOCH FROM (TIMESTAMPTZ 'epoch' + "source"."at" * INTERVAL '1 second') AT TIME ZONE @zone)
                - EXTRACT(EPOCH FROM TIMESTAMPTZ 'epoch' + "source"."at" * INTERVAL '1 second') AS bigint) AS "offset"
            FROM unnest(@instants) AS "source" ("at")
            """,
            [new NpgsqlParameter("@zone", id), new NpgsqlParameter("@instants", instants.ToArray())]), Ct);

        Assert.Equal(
            rows.Select(row => $"{Moment(row.At):O} {row.Offset}").ToArray(),
            rows.Select(row => $"{Moment(row.At):O} {store.Zone.OffsetAt(Moment(row.At).UtcTicks) / TimeSpan.TicksPerSecond}").ToArray());
    }

    [Fact]
    public async Task The_zone_is_read_by_the_first_session_which_rounds_a_period_and_never_again()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        // A store which no fixture has read the zone for.
        await using var store = new InfobaseStore(options => options
            .WithConnectionString(fixture.ConnectionString)
            .WithTimeZone(TimeZoneInfo.FindSystemTimeZoneById("Africa/Cairo"))
            .Register<Price>()
            .Register<MonthlyStockMovement>());

        // A statement which rounds a moment is refused until the rules are read: it would round it on data that is not the server's.
        var refusal = Assert.Throws<InvalidOperationException>(
            () => store.Sql.Balance<MonthlyStockMovement>(new DateTimeOffset(2026, 4, 10, 10, 0, 0, TimeSpan.Zero)));
        Assert.Contains("has not read the rules of its time zone 'Africa/Cairo'", refusal.Message);

        var nomenclature = Guid.NewGuid();
        await using (var session = await store.OpenSessionAsync(Ct))
        {
            await session.WriteAsync(TestSupport.Prices(TestSupport.Price(
                new DateTimeOffset(2026, 4, 10, 10, 0, 0, TimeSpan.Zero), nomenclature, Guid.NewGuid(), 100m)), Ct);
        }

        // The write rounded the period by the rules as PostgreSQL keeps them: at ten in the morning UTC it is noon in Cairo.
        await using (var session = await store.OpenSessionAsync(Ct))
        {
            var record = Assert.Single(await session.RecordsAsync<Price>(x => x.Nomenclature == nomenclature, Ct));
            Assert.Equal(new DateTimeOffset(2026, 4, 10, 0, 0, 0, TimeSpan.FromHours(2)), record.Period);
        }

        // The zone is read once: what the store keeps and what a read answers are one.
        Assert.Same(store.Zone, await store.ReadTimeZoneAsync(Ct));
    }

    [Fact]
    public async Task A_statement_built_after_the_zone_is_read_rounds_its_moment_by_it()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = new InfobaseStore(options => options
            .WithConnectionString(fixture.ConnectionString)
            .WithTimeZone(TimeZoneInfo.FindSystemTimeZoneById("America/Asuncion"))
            .Register<MonthlyStockMovement>());
        var moment = new DateTimeOffset(2026, 6, 16, 12, 0, 0, TimeSpan.Zero);
        await store.ReadTimeZoneAsync(Ct);

        var statement = store.Sql.Balance<MonthlyStockMovement>(moment);

        // Noon of the 16th is the morning of the 16th in Asuncion: the interval of the balance starts at the midnight of the 1st of June.
        Assert.Equal(
            new object?[] { moment, new DateTimeOffset(2026, 6, 1, 3, 0, 0, TimeSpan.Zero) },
            statement.Parameters.Select(parameter => parameter.Value).ToArray());
    }

    [Fact]
    public async Task A_session_which_never_rounds_a_period_reads_no_rules_of_the_zone()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        // The rules of the zone are asked by the rounding alone: a balance summed from the movements, balances and
        // turnovers of the whole period of a register which keeps no totals, and the write of a register without
        // periodicity need none of them, and the store is not charged for the read.
        await using var store = new InfobaseStore(options => options
            .WithConnectionString(fixture.ConnectionString)
            .WithTimeZone(TimeZoneInfo.FindSystemTimeZoneById("Africa/Cairo"))
            .Register<StockMovement>()
            .Register<StockReserve>());
        await using var session = await store.OpenSessionAsync(Ct);
        var warehouse = Guid.NewGuid();

        Assert.Empty(await session.BalanceAsync<StockMovement>(
            new DateTimeOffset(2026, 4, 10, 10, 0, 0, TimeSpan.Zero), x => x.Warehouse == warehouse, cancellationToken: Ct));
        Assert.Empty(await session.BalanceAndTurnoversAsync<StockMovement, StockFlowRow>(
            new DateTimeOffset(2026, 4, 10, 0, 0, 0, TimeSpan.Zero), new DateTimeOffset(2026, 4, 20, 0, 0, 0, TimeSpan.Zero),
            condition: x => x.Warehouse == warehouse, cancellationToken: Ct));
        var set = new RegisterSet<StockReserve> { Recorder = Guid.NewGuid() };
        set.Records.Add(new StockReserve { Warehouse = warehouse, Nomenclature = Guid.NewGuid(), Quantity = 1m });
        await session.WriteAsync(set, Ct);

        // Nothing was rounded: the store has not read the rules of its zone.
        Assert.Contains("has not read the rules of its time zone",
            Assert.Throws<InvalidOperationException>(() => store.Zone).Message);
    }

    [Fact]
    public async Task A_balance_and_turnovers_of_the_whole_period_reads_the_rules_of_the_zone_when_the_register_keeps_totals()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        // A store which no fixture has read the zone for. The rows of the whole period are cut by no interval, but the
        // balance at their start comes from the totals, which start where the rounding says: the statement rounds a
        // moment as one cut by intervals does, and the session reads the rules before it builds it.
        await using var store = new InfobaseStore(options => options
            .WithConnectionString(fixture.ConnectionString)
            .WithTimeZone(TimeZoneInfo.FindSystemTimeZoneById("Africa/Cairo"))
            .Register<MonthlyStockMovement>());
        await using var session = await store.OpenSessionAsync(Ct);

        Assert.Empty(await session.BalanceAndTurnoversAsync<MonthlyStockMovement, StockFlowRow>(
            new DateTimeOffset(2026, 5, 1, 0, 0, 0, TimeSpan.Zero), new DateTimeOffset(2026, 6, 1, 0, 0, 0, TimeSpan.Zero),
            condition: x => x.Warehouse == Guid.NewGuid(), cancellationToken: Ct));

        // The rules were read for the opening balance: the store answers its zone.
        Assert.Equal("Africa/Cairo", store.Zone.Name);
    }

    [Fact]
    public async Task A_zone_the_server_does_not_know_is_refused_by_the_code_22023()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        // The data of the machine may know a zone which the data of the server has not, and the read refuses it with
        // NotSupportedException on the code 22023 of the server. A store can carry no such zone: the builder turns an
        // id with no IANA name away when it is built, and every IANA name of .NET is a zone of the server. So the read
        // is asked here as its statements ask, over the connection of a session, and the mapping of the code to the
        // refusal is the unit test's, in ZoneReaderTests.
        await using var store = fixture.CreateStore();
        await using var session = await store.OpenSessionAsync(Ct);
        await using var command = session.Connection.CreateCommand();
        command.CommandText = "SELECT (TIMESTAMPTZ 'epoch') AT TIME ZONE @zone";
        command.Parameters.AddWithValue("@zone", "Infobase/Nowhere");

        var error = await Assert.ThrowsAsync<PostgresException>(() => command.ExecuteReaderAsync(Ct));

        Assert.Equal(PostgresErrorCodes.InvalidParameterValue, error.SqlState);
    }

    private static DateTimeOffset Moment(long seconds) => DateTimeOffset.FromUnixTimeSeconds(seconds);

    /// <summary>The moment of every clock in a zone, in seconds of the Unix epoch, as PostgreSQL reads it.</summary>
    private static async Task<long[]> MomentsAsync(InfobaseSession session, string zone, DateTime[] clocks)
    {
        var rows = await session.QueryAsync<MomentRow>(new SqlStatement(
            "SELECT EXTRACT(EPOCH FROM (\"clock\" AT TIME ZONE @zone))::bigint AS \"moment\" FROM unnest(@clocks) AS \"clock\"",
            [new NpgsqlParameter("@zone", zone), new NpgsqlParameter("@clocks", clocks)]), Ct);
        return rows.Select(row => row.Moment).ToArray();
    }

    private sealed class MomentRow
    {
        public long Moment { get; set; }
    }

    private sealed class OffsetRow
    {
        public long At { get; set; }

        public long Offset { get; set; }
    }
}
