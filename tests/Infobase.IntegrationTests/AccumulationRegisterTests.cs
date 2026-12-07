using System.Linq.Expressions;
using Infobase.IntegrationTests.Support;
using Infobase.Registers;
using Infobase.Tests.Samples;
using Xunit;

namespace Infobase.IntegrationTests;

// Every test shares its tables with the others and the same dates: a query is always narrowed
// to the dimensions of the test, as a real one is.
[Collection(PostgresFixture.CollectionName)]
public sealed class AccumulationRegisterTests(PostgresFixture fixture)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_balance_sums_the_incomes_minus_the_expenses_up_to_the_moment()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore();
        await using var session = await store.OpenSessionAsync(Ct);
        var warehouse = Guid.NewGuid();
        var lenses = Guid.NewGuid();
        var frames = Guid.NewGuid();
        var first = store.Local(2026, 3, 10);
        var second = first.AddDays(1);
        var third = first.AddDays(2);
        Expression<Func<StockMovement, bool>> mine = x => x.Warehouse == warehouse;
        await session.WriteAsync(TestSupport.Stock(first, Guid.NewGuid(), TestSupport.Income(warehouse, lenses, 10m, 100m)), Ct);
        await session.WriteAsync(TestSupport.Stock(second, Guid.NewGuid(),
            TestSupport.Expense(warehouse, lenses, 4m, 40m), TestSupport.Income(warehouse, frames, 1m, 7m)), Ct);

        var evening = Assert.Single(await session.BalanceAsync<StockMovement>(first.AddHours(23).AddMinutes(59).AddSeconds(59), mine, cancellationToken: Ct));
        Assert.Equal((lenses, 10m, 100m), (evening.Nomenclature, evening.Quantity, evening.Amount));

        // A date without time is the start of that day: the movements of that day are still ahead.
        var nextDay = Assert.Single(await session.BalanceAsync<StockMovement>(second, mine, cancellationToken: Ct));
        Assert.Equal(10m, nextDay.Quantity);

        var balances = await session.BalanceAsync<StockMovement>(third, mine, cancellationToken: Ct);
        Assert.Equal(2, balances.Count);
        var balance = balances.Single(row => row.Nomenclature == lenses);
        Assert.Equal((6m, 60m), (balance.Quantity, balance.Amount));
        Assert.Equal(1m, balances.Single(row => row.Nomenclature == frames).Quantity);
        Assert.Empty(await session.BalanceAsync<StockMovement>(first, mine, cancellationToken: Ct));
    }

    [Fact]
    public async Task A_combination_where_every_balance_is_zero_is_absent()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore();
        await using var session = await store.OpenSessionAsync(Ct);
        var warehouse = Guid.NewGuid();
        var closed = Guid.NewGuid();
        var open = Guid.NewGuid();
        var day = store.Local(2026, 3, 10);
        await session.WriteAsync(TestSupport.Stock(day, Guid.NewGuid(),
            TestSupport.Income(warehouse, closed, 5m, 50m), TestSupport.Expense(warehouse, closed, 5m, 50m),
            TestSupport.Income(warehouse, open, 5m, 50m), TestSupport.Expense(warehouse, open, 3m, 30m)), Ct);

        var balance = Assert.Single(await session.BalanceAsync<StockMovement>(day.AddDays(1), x => x.Warehouse == warehouse, cancellationToken: Ct));

        Assert.Equal((open, 2m, 20m), (balance.Nomenclature, balance.Quantity, balance.Amount));
    }

    [Fact]
    public async Task A_condition_narrows_the_balance_before_it_is_calculated()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore();
        await using var session = await store.OpenSessionAsync(Ct);
        var warehouse = Guid.NewGuid();
        var otherWarehouse = Guid.NewGuid();
        var nomenclature = Guid.NewGuid();
        var day = store.Local(2026, 3, 10);
        await session.WriteAsync(TestSupport.Stock(day, Guid.NewGuid(),
            TestSupport.Income(warehouse, nomenclature, 3m, 30m), TestSupport.Income(otherWarehouse, nomenclature, 4m, 40m)), Ct);

        var balance = Assert.Single(await session.BalanceAsync<StockMovement>(day.AddDays(1), x => x.Warehouse == warehouse, cancellationToken: Ct));

        Assert.Equal(3m, balance.Quantity);
    }

    [Fact]
    public async Task Turnovers_sum_the_movements_of_the_period()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore();
        await using var session = await store.OpenSessionAsync(Ct);
        var warehouse = Guid.NewGuid();
        var nomenclature = Guid.NewGuid();
        var first = store.Local(2026, 3, 10);
        var third = first.AddDays(2);
        var fourth = first.AddDays(3);
        Expression<Func<StockMovement, bool>> mine = x => x.Warehouse == warehouse;
        await session.WriteAsync(TestSupport.Stock(first, Guid.NewGuid(), TestSupport.Income(warehouse, nomenclature, 10m, 100m)), Ct);
        await session.WriteAsync(TestSupport.Stock(third, Guid.NewGuid(),
            TestSupport.Income(warehouse, nomenclature, 5m, 50m), TestSupport.Expense(warehouse, nomenclature, 4m, 40m)), Ct);

        var whole = Assert.Single(await session.TurnoversAsync<StockMovement, StockTurnoverRow>(first, fourth, TurnoverPeriodicity.None, mine, cancellationToken: Ct));
        var lastDay = Assert.Single(await session.TurnoversAsync<StockMovement, StockTurnoverRow>(third, fourth, TurnoverPeriodicity.None, mine, cancellationToken: Ct));
        var beforeLastDay = Assert.Single(await session.TurnoversAsync<StockMovement, StockTurnoverRow>(first, third, TurnoverPeriodicity.None, mine, cancellationToken: Ct));

        Assert.Equal((15m, 4m, 150m, 40m), (whole.QuantityIncome, whole.QuantityExpense, whole.AmountIncome, whole.AmountExpense));
        Assert.Equal((5m, 4m), (lastDay.QuantityIncome, lastDay.QuantityExpense));
        // The end of the period is not part of it.
        Assert.Equal((10m, 0m), (beforeLastDay.QuantityIncome, beforeLastDay.QuantityExpense));
    }

    [Fact]
    public async Task Turnovers_split_by_month_answer_the_start_of_every_month()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore();
        await using var session = await store.OpenSessionAsync(Ct);
        var warehouse = Guid.NewGuid();
        var nomenclature = Guid.NewGuid();
        await session.WriteAsync(TestSupport.Stock(store.Local(2026, 1, 15), Guid.NewGuid(), TestSupport.Income(warehouse, nomenclature, 1m, 10m)), Ct);
        await session.WriteAsync(TestSupport.Stock(store.Local(2026, 2, 10), Guid.NewGuid(), TestSupport.Income(warehouse, nomenclature, 2m, 20m)), Ct);
        await session.WriteAsync(TestSupport.Stock(store.Local(2026, 3, 5), Guid.NewGuid(),
            TestSupport.Income(warehouse, nomenclature, 4m, 40m), TestSupport.Expense(warehouse, nomenclature, 1m, 10m)), Ct);

        var rows = await session.TurnoversAsync<StockMovement, StockTurnoverRow>(
            store.Local(2026, 1, 1), store.Local(2026, 4, 1), TurnoverPeriodicity.Month, x => x.Warehouse == warehouse, cancellationToken: Ct);

        Assert.Equal(
            new[] { store.Local(2026, 1, 1), store.Local(2026, 2, 1), store.Local(2026, 3, 1) },
            rows.Select(row => row.Period).ToArray());
        Assert.Equal(new[] { 1m, 2m, 4m }, rows.Select(row => row.QuantityIncome).ToArray());
        Assert.Equal(new[] { 0m, 0m, 1m }, rows.Select(row => row.QuantityExpense).ToArray());
    }

    [Fact]
    public async Task The_days_of_the_turnovers_are_counted_in_the_time_zone_of_the_store()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore();
        await using var session = await store.OpenSessionAsync(Ct);
        var warehouse = Guid.NewGuid();
        var nomenclature = Guid.NewGuid();
        Expression<Func<StockMovement, bool>> mine = x => x.Warehouse == warehouse;
        // One in the morning local time is still the previous day in UTC east of Greenwich.
        await session.WriteAsync(TestSupport.Stock(store.Local(2026, 3, 15, 1, 0), Guid.NewGuid(), TestSupport.Income(warehouse, nomenclature, 1m, 10m)), Ct);

        var rows = await session.TurnoversAsync<StockMovement, StockTurnoverRow>(
            store.Local(2026, 3, 15), store.Local(2026, 3, 16), TurnoverPeriodicity.Day, mine, cancellationToken: Ct);
        var yesterday = await session.TurnoversAsync<StockMovement, StockTurnoverRow>(
            store.Local(2026, 3, 14), store.Local(2026, 3, 15), TurnoverPeriodicity.Day, mine, cancellationToken: Ct);

        var row = Assert.Single(rows);
        Assert.Equal(store.Local(2026, 3, 15), row.Period);
        Assert.Equal(1m, row.QuantityIncome);
        Assert.Empty(yesterday);
    }

    [Fact]
    public async Task The_last_hours_of_year_9999_are_the_first_day_of_year_10000_to_the_turnovers_east_of_UTC()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore(timeZone: TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin"));
        await using var session = await store.OpenSessionAsync(Ct);
        var warehouse = Guid.NewGuid();
        var nomenclature = Guid.NewGuid();
        // At 23:30 UTC on the last day of year 9999 it is 00:30 on the first of January 10000 in Berlin.
        var period = new DateTimeOffset(9999, 12, 31, 23, 30, 0, TimeSpan.Zero);
        await session.WriteAsync(TestSupport.Stock(period, Guid.NewGuid(), TestSupport.Income(warehouse, nomenclature, 3m, 30m)), Ct);

        var row = Assert.Single(await session.TurnoversAsync<StockMovement, StockTurnoverRow>(
            new DateTimeOffset(9999, 12, 31, 0, 0, 0, TimeSpan.Zero), DateTimeOffset.MaxValue, TurnoverPeriodicity.Day, x => x.Warehouse == warehouse, cancellationToken: Ct));

        // The SQL cuts the day on the clock of Berlin, and the period of the row is the moment Normalize answers for its start.
        Assert.Equal(RegisterPeriod.Normalize(RegisterPeriodicity.Day, period, store.Zone), row.Period);
        Assert.Equal(new DateTimeOffset(9999, 12, 31, 23, 0, 0, TimeSpan.Zero), row.Period);
        Assert.Equal(3m, row.QuantityIncome);
    }

    [Fact]
    public async Task Turnovers_split_by_recorder_answer_the_recorder()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore();
        await using var session = await store.OpenSessionAsync(Ct);
        var warehouse = Guid.NewGuid();
        var nomenclature = Guid.NewGuid();
        var first = store.Local(2026, 3, 10);
        var receipt = Guid.NewGuid();
        var sale = Guid.NewGuid();
        await session.WriteAsync(TestSupport.Stock(first, receipt, TestSupport.Income(warehouse, nomenclature, 3m, 30m)), Ct);
        await session.WriteAsync(TestSupport.Stock(first.AddHours(5), sale, TestSupport.Expense(warehouse, nomenclature, 1m, 10m)), Ct);

        var rows = await session.TurnoversAsync<StockMovement, StockByRecorderRow>(
            first, first.AddDays(1), TurnoverPeriodicity.Record, x => x.Warehouse == warehouse, cancellationToken: Ct);

        Assert.Equal(new Guid?[] { receipt, sale }.Order().ToArray(), rows.Select(row => row.Recorder).Order().ToArray());
        Assert.Equal(first, rows.Single(row => row.Recorder == receipt).Period);
        Assert.Equal(first.AddHours(5), rows.Single(row => row.Recorder == sale).Period);
        Assert.Equal((3m, 0m), (rows.Single(row => row.Recorder == receipt).QuantityIncome, rows.Single(row => row.Recorder == receipt).QuantityExpense));
        Assert.Equal((0m, 1m), (rows.Single(row => row.Recorder == sale).QuantityIncome, rows.Single(row => row.Recorder == sale).QuantityExpense));
    }

    [Fact]
    public async Task Balances_and_turnovers_carry_the_balance_over_the_intervals()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore();
        await using var session = await store.OpenSessionAsync(Ct);
        var warehouse = Guid.NewGuid();
        var nomenclature = Guid.NewGuid();
        await session.WriteAsync(TestSupport.Stock(store.Local(2026, 1, 10), Guid.NewGuid(), TestSupport.Income(warehouse, nomenclature, 10m, 100m)), Ct);
        await session.WriteAsync(TestSupport.Stock(store.Local(2026, 2, 10), Guid.NewGuid(),
            TestSupport.Income(warehouse, nomenclature, 5m, 50m), TestSupport.Expense(warehouse, nomenclature, 3m, 30m)), Ct);
        await session.WriteAsync(TestSupport.Stock(store.Local(2026, 3, 10), Guid.NewGuid(), TestSupport.Expense(warehouse, nomenclature, 12m, 120m)), Ct);

        var rows = await session.BalanceAndTurnoversAsync<StockMovement, StockFlowRow>(
            store.Local(2026, 2, 1), store.Local(2026, 4, 1), TurnoverPeriodicity.Month, x => x.Warehouse == warehouse, cancellationToken: Ct);

        Assert.Equal(new[] { store.Local(2026, 2, 1), store.Local(2026, 3, 1) }, rows.Select(row => row.Period).ToArray());
        var february = rows.Single(row => row.Period == store.Local(2026, 2, 1));
        var march = rows.Single(row => row.Period == store.Local(2026, 3, 1));
        Assert.Equal((10m, 5m, 3m, 2m, 12m),
            (february.QuantityBalanceBegin, february.QuantityIncome, february.QuantityExpense, february.QuantityTurnover, february.QuantityBalanceEnd));
        Assert.Equal((12m, 0m, 12m, -12m, 0m),
            (march.QuantityBalanceBegin, march.QuantityIncome, march.QuantityExpense, march.QuantityTurnover, march.QuantityBalanceEnd));
        Assert.Equal((100m, 50m, 30m, 20m, 120m),
            (february.AmountBalanceBegin, february.AmountIncome, february.AmountExpense, february.AmountTurnover, february.AmountBalanceEnd));
        Assert.Equal((120m, 0m, 120m, -120m, 0m),
            (march.AmountBalanceBegin, march.AmountIncome, march.AmountExpense, march.AmountTurnover, march.AmountBalanceEnd));
    }

    [Fact]
    public async Task A_combination_with_only_a_balance_before_the_period_gets_the_first_interval()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore();
        await using var session = await store.OpenSessionAsync(Ct);
        var warehouse = Guid.NewGuid();
        var nomenclature = Guid.NewGuid();
        await session.WriteAsync(TestSupport.Stock(store.Local(2026, 1, 10), Guid.NewGuid(), TestSupport.Income(warehouse, nomenclature, 10m, 100m)), Ct);

        var rows = await session.BalanceAndTurnoversAsync<StockMovement, StockFlowRow>(
            store.Local(2026, 2, 1), store.Local(2026, 4, 1), TurnoverPeriodicity.Month, x => x.Warehouse == warehouse, cancellationToken: Ct);

        var row = Assert.Single(rows);
        Assert.Equal(store.Local(2026, 2, 1), row.Period);
        Assert.Equal((10m, 0m, 0m, 0m, 10m),
            (row.QuantityBalanceBegin, row.QuantityIncome, row.QuantityExpense, row.QuantityTurnover, row.QuantityBalanceEnd));
    }

    [Fact]
    public async Task Turnovers_group_by_the_dimensions_of_their_grouping()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore();
        await using var session = await store.OpenSessionAsync(Ct);
        var warehouse = Guid.NewGuid();
        var otherWarehouse = Guid.NewGuid();
        var lenses = Guid.NewGuid();
        var frames = Guid.NewGuid();
        var day = store.Local(2026, 3, 10);
        await session.WriteAsync(TestSupport.Stock(day, Guid.NewGuid(),
            TestSupport.Income(warehouse, lenses, 3m, 30m), TestSupport.Income(warehouse, frames, 5m, 50m), TestSupport.Income(otherWarehouse, lenses, 7m, 70m)), Ct);
        Expression<Func<StockMovement, bool>> mine = x => x.Warehouse == warehouse || x.Warehouse == otherWarehouse;

        var byWarehouse = await session.TurnoversAsync<StockMovement, WarehouseTurnoverRow>(
            day, day.AddDays(1), TurnoverPeriodicity.None, mine, grouping: x => x.Warehouse, cancellationToken: Ct);
        var byNomenclature = await session.TurnoversAsync<StockMovement, StockTurnoverRow>(
            day, day.AddDays(1), TurnoverPeriodicity.None, mine, grouping: x => new { x.Nomenclature, x.Warehouse }, cancellationToken: Ct);
        var whole = await session.TurnoversAsync<StockMovement, WarehouseTurnoverRow>(
            day, day.AddDays(1), TurnoverPeriodicity.None, mine, grouping: x => new { }, cancellationToken: Ct);

        // Every nomenclature of a warehouse comes together.
        Assert.Equal(
            new[] { (warehouse, 8m, 80m), (otherWarehouse, 7m, 70m) }.Order().ToArray(),
            byWarehouse.Select(row => (row.Warehouse, row.QuantityIncome, row.AmountIncome)).Order().ToArray());

        // An object names several dimensions, in its order: a row per nomenclature and warehouse again.
        Assert.Equal(
            new[] { (lenses, warehouse, 3m), (frames, warehouse, 5m), (lenses, otherWarehouse, 7m) }.Order().ToArray(),
            byNomenclature.Select(row => (row.Nomenclature, row.Warehouse, row.QuantityIncome)).Order().ToArray());

        // Without a dimension the one row is the total of what the condition selects.
        Assert.Equal((15m, 150m, 0m), (Assert.Single(whole).QuantityIncome, whole[0].AmountIncome, whole[0].QuantityExpense));
    }

    [Fact]
    public async Task A_condition_over_the_columns_leaves_out_the_rows_that_do_not_match()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore();
        await using var session = await store.OpenSessionAsync(Ct);
        var warehouse = Guid.NewGuid();
        var shipping = Guid.NewGuid();
        var lenses = Guid.NewGuid();
        var day = store.Local(2026, 3, 10);
        await session.WriteAsync(TestSupport.Stock(day, Guid.NewGuid(), TestSupport.Income(warehouse, lenses, 3m, 30m)), Ct);
        await session.WriteAsync(TestSupport.Stock(day, Guid.NewGuid(), TestSupport.Expense(shipping, lenses, 2m, 20m)), Ct);
        Expression<Func<StockMovement, bool>> mine = x => x.Warehouse == warehouse || x.Warehouse == shipping;

        var incomes = await session.TurnoversAsync<StockMovement, WarehouseTurnoverRow>(
            day, day.AddDays(1), TurnoverPeriodicity.None, mine, grouping: x => x.Warehouse, having: row => row.QuantityIncome > 0m, cancellationToken: Ct);
        var losses = await session.BalanceAndTurnoversAsync<StockMovement, WarehouseFlowRow>(
            day, day.AddDays(1), TurnoverPeriodicity.None, mine, grouping: x => x.Warehouse, having: row => row.QuantityTurnover < 0m, cancellationToken: Ct);

        Assert.Equal(warehouse, Assert.Single(incomes).Warehouse);
        Assert.Equal((shipping, -2m), (Assert.Single(losses).Warehouse, losses[0].QuantityTurnover));
    }

    [Fact]
    public async Task A_condition_over_the_period_of_turnovers_compares_the_start_of_the_interval_as_an_instant()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore();
        await using var session = await store.OpenSessionAsync(Ct);
        var warehouse = Guid.NewGuid();
        var nomenclature = Guid.NewGuid();
        await session.WriteAsync(TestSupport.Stock(store.Local(2026, 1, 15), Guid.NewGuid(), TestSupport.Income(warehouse, nomenclature, 1m, 10m)), Ct);
        await session.WriteAsync(TestSupport.Stock(store.Local(2026, 2, 10), Guid.NewGuid(), TestSupport.Income(warehouse, nomenclature, 2m, 20m)), Ct);
        await session.WriteAsync(TestSupport.Stock(store.Local(2026, 3, 5), Guid.NewGuid(), TestSupport.Income(warehouse, nomenclature, 4m, 40m)), Ct);

        // The start of February on the wall clock of the store, whatever the zone of the server is.
        var february = store.Local(2026, 2, 1);
        var rows = await session.TurnoversAsync<StockMovement, StockTurnoverRow>(
            store.Local(2026, 1, 1), store.Local(2026, 4, 1), TurnoverPeriodicity.Month, x => x.Warehouse == warehouse,
            having: row => row.Period >= february, cancellationToken: Ct);

        Assert.Equal(new[] { 2m, 4m }, rows.Select(row => row.QuantityIncome).ToArray());
    }

    [Fact]
    public async Task The_balance_groups_by_the_dimensions_of_its_grouping()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore();
        await using var session = await store.OpenSessionAsync(Ct);
        var warehouse = Guid.NewGuid();
        var lenses = Guid.NewGuid();
        var frames = Guid.NewGuid();
        var closed = Guid.NewGuid();
        var day = store.Local(2026, 3, 10);
        await session.WriteAsync(TestSupport.Stock(day, Guid.NewGuid(),
            TestSupport.Income(warehouse, lenses, 3m, 30m), TestSupport.Income(warehouse, frames, 5m, 50m),
            TestSupport.Income(warehouse, closed, 5m, 50m), TestSupport.Expense(warehouse, closed, 5m, 50m)), Ct);
        Expression<Func<StockMovement, bool>> mine = x => x.Warehouse == warehouse;

        var byWarehouse = Assert.Single(await session.BalanceAsync<StockMovement>(day.AddDays(1), mine, grouping: x => x.Warehouse, cancellationToken: Ct));
        var many = await session.BalanceAsync<StockMovement>(day.AddDays(1), mine, having: x => x.Quantity > 4m, cancellationToken: Ct);
        var open = await session.BalanceAsync<StockMovement>(day.AddDays(1), mine, having: x => x.Amount >= 0m, cancellationToken: Ct);

        // The nomenclatures of the warehouse come together, the one brought back to zero included; the dimension outside the grouping keeps its default value.
        Assert.Equal((warehouse, Guid.Empty, 8m, 80m), (byWarehouse.Warehouse, byWarehouse.Nomenclature, byWarehouse.Quantity, byWarehouse.Amount));

        // A condition over the columns compares the balance of a row, and the rows brought to zero stay out of it.
        Assert.Equal(frames, Assert.Single(many).Nomenclature);
        Assert.Equal(2, open.Count);
    }

    [Fact]
    public async Task Writing_the_movements_of_a_recorder_again_leaves_only_the_new_ones()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore();
        await using var session = await store.OpenSessionAsync(Ct);
        var warehouse = Guid.NewGuid();
        var nomenclature = Guid.NewGuid();
        var recorder = Guid.NewGuid();
        var day = store.Local(2026, 3, 10);
        await session.WriteAsync(TestSupport.Stock(day, recorder,
            TestSupport.Income(warehouse, nomenclature, 10m, 100m), TestSupport.Income(warehouse, nomenclature, 5m, 50m)), Ct);

        await session.WriteAsync(TestSupport.Stock(day.AddHours(1), recorder, TestSupport.Income(warehouse, nomenclature, 2m, 20m)), Ct);

        var row = Assert.Single(await session.TurnoversAsync<StockMovement, StockTurnoverRow>(day, day.AddDays(1), TurnoverPeriodicity.None, x => x.Recorder == recorder, cancellationToken: Ct));
        Assert.Equal(2m, row.QuantityIncome);
        var record = Assert.Single(await session.RecordsAsync<StockMovement>(x => x.Recorder == recorder, Ct));
        Assert.Equal(1, record.LineNumber);
        Assert.Equal(MovementType.Income, record.Movement);
    }

    [Fact]
    public async Task A_set_of_a_recorder_without_a_period_leaves_its_records()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore();
        await using var session = await store.OpenSessionAsync(Ct);
        var warehouse = Guid.NewGuid();
        var nomenclature = Guid.NewGuid();
        var recorder = Guid.NewGuid();
        var day = store.Local(2026, 3, 10);
        await session.WriteAsync(TestSupport.Stock(day, recorder, TestSupport.Income(warehouse, nomenclature, 10m, 100m)), Ct);

        var set = TestSupport.Stock(default, recorder, TestSupport.Income(warehouse, nomenclature, 2m, 20m));
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => session.WriteAsync(set, Ct));

        Assert.Contains("set Period of the set", error.Message);
        Assert.Equal(10m, Assert.Single(await session.RecordsAsync<StockMovement>(x => x.Recorder == recorder, Ct)).Quantity);
    }

    [Fact]
    public async Task An_empty_set_of_a_recorder_needs_no_period_to_clear_it()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore();
        await using var session = await store.OpenSessionAsync(Ct);
        var warehouse = Guid.NewGuid();
        var nomenclature = Guid.NewGuid();
        var recorder = Guid.NewGuid();
        await session.WriteAsync(TestSupport.Stock(store.Local(2026, 3, 10), recorder, TestSupport.Income(warehouse, nomenclature, 10m, 100m)), Ct);

        await session.WriteAsync(new RegisterSet<StockMovement> { Recorder = recorder }, Ct);

        Assert.Empty(await session.RecordsAsync<StockMovement>(x => x.Recorder == recorder, Ct));
    }

    [Fact]
    public async Task Many_sessions_write_their_recorders_at_the_same_time()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore();
        await using var session = await store.OpenSessionAsync(Ct);
        var warehouse = Guid.NewGuid();
        var nomenclature = Guid.NewGuid();
        var day = store.Local(2026, 3, 10);

        await Task.WhenAll(Enumerable.Range(0, 12).Select(async _ =>
        {
            await using var writer = await store.OpenSessionAsync(Ct);
            await writer.WriteAsync(TestSupport.Stock(day, Guid.NewGuid(), TestSupport.Income(warehouse, nomenclature, 1m, 1m)), Ct);
        }));

        Assert.Equal(12m, Assert.Single(await session.BalanceAsync<StockMovement>(day.AddDays(1), x => x.Warehouse == warehouse, cancellationToken: Ct)).Quantity);
    }

    [Fact]
    public async Task A_turnover_register_sums_its_resources_and_has_no_balance()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore();
        await using var session = await store.OpenSessionAsync(Ct);
        var warehouse = Guid.NewGuid();
        var first = store.Local(2026, 3, 10);
        await session.WriteAsync(TestSupport.Sales(first, Guid.NewGuid(),
            new Sale { Warehouse = warehouse, Quantity = 3m, Order = Guid.NewGuid() }, new Sale { Warehouse = warehouse, Quantity = 4m }), Ct);
        await session.WriteAsync(TestSupport.Sales(first.AddDays(1), Guid.NewGuid(), new Sale { Warehouse = warehouse, Quantity = 5m }), Ct);

        var row = Assert.Single(await session.TurnoversAsync<Sale, SaleTurnoverRow>(first, first.AddDays(2), TurnoverPeriodicity.None, x => x.Warehouse == warehouse, cancellationToken: Ct));

        Assert.Equal(warehouse, row.Warehouse);
        Assert.Equal(12m, row.QuantityTurnover);
        Assert.Contains("has no balances",
            (await Assert.ThrowsAsync<InvalidOperationException>(() => session.BalanceAsync<Sale>(first.AddDays(2), cancellationToken: Ct))).Message);
    }

    [Fact]
    public async Task The_turnovers_of_the_day_the_zone_skips_midnight_start_where_the_rounding_starts()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        // In Cairo the clocks go forward at midnight on 24 April 2026, and that midnight is on no clock: the day began at 22:00 UTC the day before.
        await using var store = fixture.CreateStore(timeZone: TimeZoneInfo.FindSystemTimeZoneById("Africa/Cairo"));
        await using var session = await store.OpenSessionAsync(Ct);
        var warehouse = Guid.NewGuid();
        var nomenclature = Guid.NewGuid();
        var noon = store.Local(2026, 4, 24, 12, 0, 0);
        await session.WriteAsync(TestSupport.Stock(noon, Guid.NewGuid(), TestSupport.Income(warehouse, nomenclature, 3m, 30m)), Ct);

        var row = Assert.Single(await session.TurnoversAsync<StockMovement, StockTurnoverRow>(
            store.Local(2026, 4, 24), store.Local(2026, 4, 25), TurnoverPeriodicity.Day, x => x.Warehouse == warehouse, cancellationToken: Ct));

        // The SQL cuts the day where PostgreSQL starts it, and it is the moment Normalize answers for its start.
        Assert.Equal(RegisterPeriod.Normalize(RegisterPeriodicity.Day, noon, store.Zone), row.Period);
        Assert.Equal(new DateTimeOffset(2026, 4, 24, 0, 0, 0, TimeSpan.FromHours(2)), row.Period);
        Assert.Equal(3m, row.QuantityIncome);
    }

    [Fact]
    public async Task A_movement_is_of_one_day_to_the_rounding_and_to_the_turnovers_on_the_rules_of_the_zone_as_PostgreSQL_keeps_them()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        // PostgreSQL keeps Asuncion at UTC-3 from October of 2024 on. Data that knows nothing of that reads half past midnight of the 16th of June
        // 2026 on the 15th: the rounding and the SQL were of two minds on such a day, and a movement was of one day to each.
        await using var store = fixture.CreateStore(timeZone: TimeZoneInfo.FindSystemTimeZoneById("America/Asuncion"));
        await using var session = await store.OpenSessionAsync(Ct);
        var warehouse = Guid.NewGuid();
        var nomenclature = Guid.NewGuid();
        var movement = new DateTimeOffset(2026, 6, 16, 3, 30, 0, TimeSpan.Zero);
        await session.WriteAsync(TestSupport.Stock(movement, Guid.NewGuid(), TestSupport.Income(warehouse, nomenclature, 3m, 30m)), Ct);

        var row = Assert.Single(await session.TurnoversAsync<StockMovement, StockTurnoverRow>(
            new DateTimeOffset(2026, 6, 13, 0, 0, 0, TimeSpan.Zero), new DateTimeOffset(2026, 6, 18, 0, 0, 0, TimeSpan.Zero),
            TurnoverPeriodicity.Day, x => x.Warehouse == warehouse, cancellationToken: Ct));

        // The SQL cuts the day where the rounding starts it, and both count on the clock of PostgreSQL: the 16th.
        Assert.Equal(RegisterPeriod.Normalize(RegisterPeriodicity.Day, movement, store.Zone), row.Period);
        Assert.Equal(new DateTimeOffset(2026, 6, 16, 0, 0, 0, TimeSpan.FromHours(-3)), row.Period);
        Assert.Equal(3m, row.QuantityIncome);
    }
}
