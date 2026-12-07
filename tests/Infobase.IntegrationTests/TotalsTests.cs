using System.Data;
using System.Linq.Expressions;
using Infobase.IntegrationTests.Support;
using Infobase.Registers;
using Infobase.Tests.Samples;
using Npgsql;
using Xunit;

namespace Infobase.IntegrationTests;

// Every test keeps to a warehouse of its own and calculates the totals it needs itself: the tables are shared.
[Collection(PostgresFixture.CollectionName)]
public sealed class TotalsTests(PostgresFixture fixture)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Until_the_first_recalculation_the_balance_is_the_sum_of_the_movements_and_a_write_touches_no_totals()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore();
        await using var session = await store.OpenSessionAsync(Ct);
        var warehouse = Guid.NewGuid();
        var lenses = Guid.NewGuid();
        await WriteAsync(session, store.Local(2026, 1, 10), TestSupport.MonthlyIncome(warehouse, lenses, 10m, 100m));

        // The register has its movements and no totals, as before its first recalculation.
        await ExecuteAsync(session, "DELETE FROM \"reg\".\"monthly_stock_totals\"");
        await WriteAsync(session, store.Local(2026, 2, 10), TestSupport.MonthlyExpense(warehouse, lenses, 4m, 40m));

        var balance = Assert.Single(await BalanceAsync(session, store.Local(2026, 3, 1), warehouse));

        Assert.Equal((lenses, 6m, 60m), (balance.Nomenclature, balance.Quantity, balance.Amount));
        Assert.Empty(await TotalsAsync(session, warehouse));
    }

    [Fact]
    public async Task The_recalculation_builds_the_balance_of_every_interval_where_it_is_not_zero()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore();
        await using var session = await store.OpenSessionAsync(Ct);
        var goods = await WriteGoodsAsync(store, session);

        var rows = await TotalsAsync(session, goods.Warehouse);
        var lenses = rows.Where(row => row.Nomenclature == goods.Lenses).ToList();

        // The balance of April is zero and has no row, but for the row of zeros of the latest interval.
        Assert.Equal(
            new[] { (store.Local(2026, 2, 1), 10m, 100m), (store.Local(2026, 3, 1), 6m, 60m), (Horizon(store), 0m, 0m) },
            lenses.Select(row => (row.Period, row.Quantity, row.Amount)).ToArray());

        // A combination carries its balance through the intervals without movements, to the interval after the current one.
        var frames = rows.Where(row => row.Nomenclature == goods.Frames).ToList();
        Assert.Equal(Intervals(store, store.Local(2026, 3, 1), Horizon(store)), frames.Select(row => row.Period).ToArray());
        Assert.All(frames, row => Assert.Equal((5m, 50m), (row.Quantity, row.Amount)));
    }

    [Fact]
    public async Task The_balance_is_read_from_the_totals_at_the_start_of_an_interval_and_inside_it()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore();
        await using var session = await store.OpenSessionAsync(Ct);
        var goods = await WriteGoodsAsync(store, session);
        await WriteAsync(session, store.Local(2026, 3, 12, 12, 0), TestSupport.MonthlyIncome(goods.Warehouse, goods.Lenses, 3m, 30m));

        var february = await BalanceAsync(session, store.Local(2026, 2, 1), goods.Warehouse);
        var march = await BalanceAsync(session, store.Local(2026, 3, 1), goods.Warehouse);

        Assert.Equal(10m, Assert.Single(february).Quantity);
        Assert.Equal(
            new[] { (goods.Lenses, 6m), (goods.Frames, 5m) }.Order().ToArray(),
            march.Select(row => (row.Nomenclature, row.Quantity)).Order().ToArray());

        // The 20th is a boundary of nothing: the totals of March and the movements of March since its start, 3 in and 6 out.
        var later = await BalanceAsync(session, store.Local(2026, 3, 20), goods.Warehouse);
        Assert.Equal(
            new[] { (goods.Lenses, 3m, 30m), (goods.Frames, 5m, 50m) }.Order().ToArray(),
            later.Select(row => (row.Nomenclature, row.Quantity, row.Amount)).Order().ToArray());
        Assert.Equal(store.Local(2026, 3, 20), later[0].Period);
    }

    [Fact]
    public async Task A_write_in_the_current_interval_corrects_the_totals_of_the_next_one()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore();
        await using var session = await store.OpenSessionAsync(Ct);
        var (warehouse, lenses) = await TenLensesInJanuaryAsync(store, session);

        await WriteAsync(session, DateTimeOffset.UtcNow, TestSupport.MonthlyIncome(warehouse, lenses, 5m, 50m));

        Assert.Equal(15m, Assert.Single(await BalanceAsync(session, Horizon(store), warehouse)).Quantity);
        Assert.Equal(15m, Assert.Single(await BalanceAsync(session, DateTimeOffset.UtcNow.AddMinutes(1), warehouse)).Quantity);
    }

    [Fact]
    public async Task A_backdated_write_corrects_every_interval_after_it_and_no_other()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore();
        await using var session = await store.OpenSessionAsync(Ct);
        var (warehouse, lenses) = await TenLensesInJanuaryAsync(store, session);

        await WriteAsync(session, store.Local(2026, 2, 10), TestSupport.MonthlyExpense(warehouse, lenses, 4m, 40m));

        var rows = await TotalsAsync(session, warehouse);
        Assert.Equal(10m, rows.Single(row => row.Period == store.Local(2026, 2, 1)).Quantity);
        Assert.All(rows.Where(row => row.Period > store.Local(2026, 2, 1)), row => Assert.Equal((6m, 60m), (row.Quantity, row.Amount)));
        Assert.Equal(10m, Assert.Single(await BalanceAsync(session, store.Local(2026, 2, 1), warehouse)).Quantity);
        Assert.Equal(6m, Assert.Single(await BalanceAsync(session, store.Local(2026, 3, 1), warehouse)).Quantity);
    }

    [Fact]
    public async Task A_backdated_first_movement_of_a_combination_gets_it_rows()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore();
        await using var session = await store.OpenSessionAsync(Ct);
        var (warehouse, _) = await TenLensesInJanuaryAsync(store, session);
        var frames = Guid.NewGuid();

        await WriteAsync(session, store.Local(2026, 2, 10), TestSupport.MonthlyIncome(warehouse, frames, 7m, 70m));

        var march = await BalanceAsync(session, store.Local(2026, 3, 1), warehouse);
        var now = await BalanceAsync(session, DateTimeOffset.UtcNow.AddMinutes(1), warehouse);

        Assert.Equal(7m, Assert.Single(march, row => row.Nomenclature == frames).Quantity);
        Assert.Equal(7m, Assert.Single(now, row => row.Nomenclature == frames).Quantity);
        Assert.DoesNotContain(await TotalsAsync(session, warehouse), row => row.Nomenclature == frames && row.Period <= store.Local(2026, 2, 1));
    }

    [Fact]
    public async Task A_combination_with_a_zero_balance_that_a_backdated_write_reopens_gets_rows()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore();
        await using var session = await store.OpenSessionAsync(Ct);
        var warehouse = Guid.NewGuid();
        var lenses = Guid.NewGuid();
        await WriteAsync(session, store.Local(2026, 1, 10), TestSupport.MonthlyIncome(warehouse, lenses, 10m, 100m));
        await WriteAsync(session, store.Local(2026, 1, 20), TestSupport.MonthlyExpense(warehouse, lenses, 10m, 100m));
        await session.RecalculateTotalsAsync<MonthlyStockMovement>(cancellationToken: Ct);

        // A combination with a zero balance keeps one row, of zeros, in the latest interval alone.
        var zero = Assert.Single(await TotalsAsync(session, warehouse));
        Assert.Equal((Horizon(store), 0m), (zero.Period, zero.Quantity));

        await WriteAsync(session, store.Local(2026, 2, 10), TestSupport.MonthlyIncome(warehouse, lenses, 3m, 30m));

        Assert.Equal(3m, Assert.Single(await BalanceAsync(session, store.Local(2026, 3, 1), warehouse)).Quantity);
        Assert.Equal(3m, Assert.Single(await BalanceAsync(session, DateTimeOffset.UtcNow.AddMinutes(1), warehouse)).Quantity);
    }

    [Fact]
    public async Task A_combination_that_returns_to_zero_has_no_balance()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore();
        await using var session = await store.OpenSessionAsync(Ct);
        var (warehouse, lenses) = await TenLensesInJanuaryAsync(store, session);

        await WriteAsync(session, store.Local(2026, 2, 10), TestSupport.MonthlyExpense(warehouse, lenses, 10m, 100m));

        Assert.Empty(await BalanceAsync(session, store.Local(2026, 3, 1), warehouse));
        Assert.Empty(await BalanceAsync(session, DateTimeOffset.UtcNow.AddMinutes(1), warehouse));
        Assert.Equal(10m, Assert.Single(await BalanceAsync(session, store.Local(2026, 2, 1), warehouse)).Quantity);
    }

    [Fact]
    public async Task Writing_the_set_of_a_recorder_again_replaces_its_difference()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore();
        await using var session = await store.OpenSessionAsync(Ct);
        var warehouse = Guid.NewGuid();
        var lenses = Guid.NewGuid();
        var frames = Guid.NewGuid();
        var recorder = Guid.NewGuid();
        var january = store.Local(2026, 1, 10);
        await session.WriteAsync(TestSupport.MonthlyStock(january, recorder, TestSupport.MonthlyIncome(warehouse, lenses, 10m, 100m)), Ct);
        await session.RecalculateTotalsAsync<MonthlyStockMovement>(cancellationToken: Ct);

        await session.WriteAsync(TestSupport.MonthlyStock(january, recorder,
            TestSupport.MonthlyIncome(warehouse, lenses, 7m, 70m), TestSupport.MonthlyIncome(warehouse, frames, 2m, 20m)), Ct);

        var balance = await BalanceAsync(session, store.Local(2026, 2, 1), warehouse);

        Assert.Equal(2, balance.Count);
        Assert.Equal(7m, balance.Single(row => row.Nomenclature == lenses).Quantity);
        Assert.Equal(2m, balance.Single(row => row.Nomenclature == frames).Quantity);
    }

    [Fact]
    public async Task Moving_the_set_of_a_recorder_to_another_period_moves_the_balance_between_the_intervals()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore();
        await using var session = await store.OpenSessionAsync(Ct);
        var warehouse = Guid.NewGuid();
        var lenses = Guid.NewGuid();
        var recorder = Guid.NewGuid();
        await session.WriteAsync(TestSupport.MonthlyStock(store.Local(2026, 1, 10), recorder, TestSupport.MonthlyIncome(warehouse, lenses, 10m, 100m)), Ct);
        await session.RecalculateTotalsAsync<MonthlyStockMovement>(cancellationToken: Ct);

        await session.WriteAsync(TestSupport.MonthlyStock(store.Local(2026, 3, 10), recorder, TestSupport.MonthlyIncome(warehouse, lenses, 10m, 100m)), Ct);

        Assert.Empty(await BalanceAsync(session, store.Local(2026, 2, 1), warehouse));
        Assert.Empty(await BalanceAsync(session, store.Local(2026, 3, 1), warehouse));
        Assert.Equal(10m, Assert.Single(await BalanceAsync(session, store.Local(2026, 4, 1), warehouse)).Quantity);
    }

    [Fact]
    public async Task The_first_write_after_the_start_of_an_interval_opens_it_for_every_combination()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore();
        await using var session = await store.OpenSessionAsync(Ct);
        var warehouse = Guid.NewGuid();
        var lenses = Guid.NewGuid();
        var frames = Guid.NewGuid();
        await WriteAsync(session, store.Local(2026, 1, 10), TestSupport.MonthlyIncome(warehouse, lenses, 10m, 100m));
        await WriteAsync(session, DateTimeOffset.UtcNow, TestSupport.MonthlyIncome(warehouse, lenses, 5m, 50m));
        await session.RecalculateTotalsAsync<MonthlyStockMovement>(cancellationToken: Ct);

        // The interval of today is closed again, as it is before its first write.
        var current = RegisterPeriod.Normalize(RegisterPeriodicity.Month, DateTimeOffset.UtcNow, store.Zone);
        await ExecuteAsync(session, "DELETE FROM \"reg\".\"monthly_stock_totals\" WHERE \"period\" >= @p", new NpgsqlParameter("@p", current.ToUniversalTime()));

        // Until an interval is opened, the balance is summed from the movements.
        Assert.Equal(15m, Assert.Single(await BalanceAsync(session, DateTimeOffset.UtcNow.AddMinutes(1), warehouse)).Quantity);

        await WriteAsync(session, DateTimeOffset.UtcNow, TestSupport.MonthlyIncome(warehouse, frames, 1m, 10m));

        var rows = await TotalsAsync(session, warehouse);
        Assert.Equal(10m, rows.Single(row => row.Nomenclature == lenses && row.Period == current).Quantity);
        Assert.Equal(15m, rows.Single(row => row.Nomenclature == lenses && row.Period == Horizon(store)).Quantity);
        Assert.Equal(1m, rows.Single(row => row.Nomenclature == frames && row.Period == Horizon(store)).Quantity);
        var balance = await BalanceAsync(session, DateTimeOffset.UtcNow.AddMinutes(1), warehouse);
        Assert.Equal(15m, balance.Single(row => row.Nomenclature == lenses).Quantity);
        Assert.Equal(1m, balance.Single(row => row.Nomenclature == frames).Quantity);
    }

    [Fact]
    public async Task A_condition_over_the_dimensions_alone_is_answered_from_the_totals_and_any_other_sums_the_movements()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore();
        await using var session = await store.OpenSessionAsync(Ct);
        var goods = await WriteGoodsAsync(store, session);
        var march = store.Local(2026, 3, 1);

        var balance = await session.BalanceAsync<MonthlyStockMovement>(march, x => x.Warehouse == goods.Warehouse, cancellationToken: Ct);
        var narrowed = await session.BalanceAsync<MonthlyStockMovement>(
            march, x => x.Warehouse == goods.Warehouse && x.Nomenclature == goods.Lenses, cancellationToken: Ct);

        // The totals of the interval answer a condition over the dimensions: they carry whole combinations.
        Assert.Equal(
            new[] { (goods.Lenses, 6m), (goods.Frames, 5m) }.Order().ToArray(),
            balance.Select(row => (row.Nomenclature, row.Quantity)).Order().ToArray());
        Assert.Equal(6m, Assert.Single(narrowed).Quantity);

        // A condition over anything else sums the movements: only the incomes are left, 10 lenses and 5 frames.
        var incomes = await session.BalanceAsync<MonthlyStockMovement>(
            march, x => x.Warehouse == goods.Warehouse && x.Movement == MovementType.Income, cancellationToken: Ct);
        Assert.Equal(
            new[] { (goods.Lenses, 10m), (goods.Frames, 5m) }.Order().ToArray(),
            incomes.Select(row => (row.Nomenclature, row.Quantity)).Order().ToArray());
    }

    [Fact]
    public async Task Balances_and_turnovers_open_with_the_totals()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore();
        await using var session = await store.OpenSessionAsync(Ct);
        var goods = await WriteGoodsAsync(store, session);

        var rows = await session.BalanceAndTurnoversAsync<MonthlyStockMovement, StockFlowRow>(
            store.Local(2026, 2, 1), store.Local(2026, 3, 1), TurnoverPeriodicity.None, x => x.Warehouse == goods.Warehouse, cancellationToken: Ct);

        var lenses = Assert.Single(rows, row => row.Nomenclature == goods.Lenses);
        var frames = Assert.Single(rows, row => row.Nomenclature == goods.Frames);

        Assert.Equal((10m, 0m, 4m, -4m, 6m),
            (lenses.QuantityBalanceBegin, lenses.QuantityIncome, lenses.QuantityExpense, lenses.QuantityTurnover, lenses.QuantityBalanceEnd));
        Assert.Equal((100m, 0m, 40m, -40m, 60m),
            (lenses.AmountBalanceBegin, lenses.AmountIncome, lenses.AmountExpense, lenses.AmountTurnover, lenses.AmountBalanceEnd));
        Assert.Equal((0m, 5m, 0m, 5m, 5m),
            (frames.QuantityBalanceBegin, frames.QuantityIncome, frames.QuantityExpense, frames.QuantityTurnover, frames.QuantityBalanceEnd));
    }

    [Fact]
    public async Task A_balance_grouped_by_a_part_of_the_dimensions_is_answered_from_the_totals()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore();
        await using var session = await store.OpenSessionAsync(Ct);
        var goods = await WriteGoodsAsync(store, session);
        var march = store.Local(2026, 3, 1);

        // January: 10 lenses come in. February: 4 go out, and 5 frames come in. March: 6 lenses go out.
        var byWarehouse = Assert.Single(await session.BalanceAsync<MonthlyStockMovement>(
            march, x => x.Warehouse == goods.Warehouse, grouping: x => x.Warehouse, cancellationToken: Ct));
        var many = await session.BalanceAsync<MonthlyStockMovement>(
            march, x => x.Warehouse == goods.Warehouse, having: x => x.Quantity > 5m, cancellationToken: Ct);

        // The totals are kept per nomenclature, and sum to the balance of the warehouse.
        Assert.Equal((11m, 110m), (byWarehouse.Quantity, byWarehouse.Amount));

        // A condition over the columns compares the balance of a row: the 6 lenses, not the 5 frames.
        Assert.Equal(goods.Lenses, Assert.Single(many).Nomenclature);

        var flows = await session.BalanceAndTurnoversAsync<MonthlyStockMovement, WarehouseFlowRow>(
            store.Local(2026, 2, 1), store.Local(2026, 4, 1), TurnoverPeriodicity.Month, x => x.Warehouse == goods.Warehouse,
            grouping: x => x.Warehouse, cancellationToken: Ct);

        Assert.Equal(new[] { store.Local(2026, 2, 1), store.Local(2026, 3, 1) }, flows.Select(row => row.Period).ToArray());
        Assert.Equal(
            new[] { (10m, 5m, 4m, 1m, 11m), (11m, 0m, 6m, -6m, 5m) },
            flows.Select(row => (row.QuantityBalanceBegin, row.QuantityIncome, row.QuantityExpense, row.QuantityTurnover, row.QuantityBalanceEnd)).ToArray());
    }

    [Fact]
    public async Task The_intervals_of_the_totals_start_on_the_wall_clock_of_the_store()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore();
        await using var session = await store.OpenSessionAsync(Ct);
        var warehouse = Guid.NewGuid();
        var lenses = Guid.NewGuid();
        // One in the evening of the 31st of March is March on the wall clock of the store, whatever the zone of the server is.
        await WriteAsync(session, store.Local(2026, 3, 31, 23, 0), TestSupport.MonthlyIncome(warehouse, lenses, 10m, 100m));
        await session.RecalculateTotalsAsync<MonthlyStockMovement>(cancellationToken: Ct);

        Assert.Equal(store.Local(2026, 4, 1), (await TotalsAsync(session, warehouse))[0].Period);
        Assert.Equal(10m, Assert.Single(await BalanceAsync(session, store.Local(2026, 4, 1), warehouse)).Quantity);
        Assert.Empty(await BalanceAsync(session, store.Local(2026, 3, 1), warehouse));
    }

    [Fact]
    public async Task A_movement_in_the_last_interval_of_the_clock_is_written_and_changes_no_total()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        // At 23:30 UTC on the last day of year 9999 it is 00:30 on the first of January 10000 in Berlin: the last month whose start the clock holds.
        await using var store = fixture.CreateStore(timeZone: TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin"));
        await using var session = await store.OpenSessionAsync(Ct);
        var warehouse = Guid.NewGuid();
        var lenses = Guid.NewGuid();
        var period = new DateTimeOffset(9999, 12, 31, 23, 30, 0, TimeSpan.Zero);
        await WriteAsync(session, period, TestSupport.MonthlyIncome(warehouse, lenses, 5m, 50m));

        var record = Assert.Single(await session.RecordsAsync<MonthlyStockMovement>(x => x.Warehouse == warehouse, Ct));
        Assert.Equal(period, record.Period);
        Assert.Empty(await TotalsAsync(session, warehouse));
    }

    [Fact]
    public async Task Totals_by_day_with_a_text_dimension_are_kept_the_same_way()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore();
        await using var session = await store.OpenSessionAsync(Ct);
        var nomenclature = Guid.NewGuid();
        Expression<Func<BatchStockMovement, bool>> central = x => x.Store == "central" && x.Nomenclature == nomenclature;
        await session.WriteAsync(TestSupport.BatchStock(store.Local(2026, 3, 10, 10, 0), Guid.NewGuid(), TestSupport.BatchIncome("central", nomenclature, 3m)), Ct);
        await session.WriteAsync(TestSupport.BatchStock(store.Local(2026, 3, 11, 9, 0), Guid.NewGuid(), TestSupport.BatchExpense("central", nomenclature, 1m)), Ct);
        await session.RecalculateTotalsAsync<BatchStockMovement>(cancellationToken: Ct);

        Assert.Empty(await session.BalanceAsync<BatchStockMovement>(store.Local(2026, 3, 10), central, cancellationToken: Ct));
        Assert.Equal(3m, Assert.Single(await session.BalanceAsync<BatchStockMovement>(store.Local(2026, 3, 11), central, cancellationToken: Ct)).Quantity);
        Assert.Equal(2m, Assert.Single(await session.BalanceAsync<BatchStockMovement>(store.Local(2026, 3, 12), central, cancellationToken: Ct)).Quantity);

        await session.WriteAsync(TestSupport.BatchStock(store.Local(2026, 3, 12, 12, 0), Guid.NewGuid(), TestSupport.BatchIncome("central", nomenclature, 5m)), Ct);

        // The start of the 12th is a boundary: the income of that day is still ahead of it.
        Assert.Equal(2m, Assert.Single(await session.BalanceAsync<BatchStockMovement>(store.Local(2026, 3, 12), central, cancellationToken: Ct)).Quantity);
        Assert.Equal(7m, Assert.Single(await session.BalanceAsync<BatchStockMovement>(store.Local(2026, 3, 12, 13, 0), central, cancellationToken: Ct)).Quantity);
        Assert.Equal(7m, Assert.Single(await session.BalanceAsync<BatchStockMovement>(store.Local(2026, 3, 13), central, cancellationToken: Ct)).Quantity);
    }

    [Fact]
    public async Task Totals_of_a_register_without_dimensions_are_kept_the_same_way()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore();
        await using var session = await store.OpenSessionAsync(Ct);

        // The register starts over: it is one combination of dimensions, the whole of it.
        await ExecuteAsync(session, "DELETE FROM \"reg\".\"till\"");
        await ExecuteAsync(session, "DELETE FROM \"reg\".\"till_totals\"");
        await session.WriteAsync(TestSupport.Till(store.Local(2026, 3, 10, 9, 0), Guid.NewGuid(), TestSupport.TillIncome(100m)), Ct);
        await session.WriteAsync(TestSupport.Till(store.Local(2026, 3, 11, 9, 0), Guid.NewGuid(), TestSupport.TillExpense(30m)), Ct);
        await session.RecalculateTotalsAsync<TillMovement>(cancellationToken: Ct);

        Assert.Empty(await session.BalanceAsync<TillMovement>(store.Local(2026, 3, 10), cancellationToken: Ct));
        Assert.Equal(100m, Assert.Single(await session.BalanceAsync<TillMovement>(store.Local(2026, 3, 11), cancellationToken: Ct)).Amount);
        Assert.Equal(70m, Assert.Single(await session.BalanceAsync<TillMovement>(store.Local(2026, 3, 12), cancellationToken: Ct)).Amount);

        await session.WriteAsync(TestSupport.Till(store.Local(2026, 3, 12, 12, 0), Guid.NewGuid(), TestSupport.TillIncome(5m)), Ct);

        Assert.Equal(70m, Assert.Single(await session.BalanceAsync<TillMovement>(store.Local(2026, 3, 12), cancellationToken: Ct)).Amount);
        Assert.Equal(75m, Assert.Single(await session.BalanceAsync<TillMovement>(store.Local(2026, 3, 13), cancellationToken: Ct)).Amount);
    }

    [Fact]
    public async Task An_interval_where_every_balance_is_zero_is_opened_all_the_same()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore();
        await using var session = await store.OpenSessionAsync(Ct);
        var item = Guid.NewGuid();
        Expression<Func<BatchStockMovement, bool>> central = x => x.Store == "central" && x.Nomenclature == item;

        // The register starts over, with a single combination of dimensions: 3 in on the 10th of March, 3 out on the 12th.
        await ExecuteAsync(session, "DELETE FROM \"reg\".\"batch_stock\"");
        await ExecuteAsync(session, "DELETE FROM \"reg\".\"batch_stock_totals\"");
        await session.WriteAsync(TestSupport.BatchStock(store.Local(2026, 3, 10, 10, 0), Guid.NewGuid(), TestSupport.BatchIncome("central", item, 3m)), Ct);
        await session.WriteAsync(TestSupport.BatchStock(store.Local(2026, 3, 12, 10, 0), Guid.NewGuid(), TestSupport.BatchExpense("central", item, 3m)), Ct);
        await session.RecalculateTotalsAsync<BatchStockMovement>(cancellationToken: Ct);

        // From the 13th on the balance is zero: one row of zeros stays, in the latest interval alone.
        Assert.Equal(
            new[] { (store.Local(2026, 3, 11), 3m), (store.Local(2026, 3, 12), 3m), (DayHorizon(store), 0m) },
            (await DailyTotalsAsync(session, item)).Select(row => (row.Period, row.Quantity)).ToArray());
        Assert.Empty(await session.BalanceAsync<BatchStockMovement>(store.Local(2026, 3, 13), central, cancellationToken: Ct));

        // The interval of today is closed again: the horizon falls back to the 12th of March.
        var current = RegisterPeriod.Normalize(RegisterPeriodicity.Day, DateTimeOffset.UtcNow, store.Zone);
        await ExecuteAsync(session, "DELETE FROM \"reg\".\"batch_stock_totals\" WHERE \"period\" >= @p", new NpgsqlParameter("@p", current.ToUniversalTime()));

        await session.WriteAsync(TestSupport.BatchStock(DateTimeOffset.UtcNow, Guid.NewGuid(), TestSupport.BatchIncome("central", item, 1m)), Ct);

        // The row of zeros was carried through the closed intervals and left none behind.
        Assert.Equal(
            new[] { (store.Local(2026, 3, 11), 3m), (store.Local(2026, 3, 12), 3m), (DayHorizon(store), 1m) },
            (await DailyTotalsAsync(session, item)).Select(row => (row.Period, row.Quantity)).ToArray());
        Assert.Equal(1m, Assert.Single(await session.BalanceAsync<BatchStockMovement>(DateTimeOffset.UtcNow.AddMinutes(1), central, cancellationToken: Ct)).Quantity);
    }

    [Fact]
    public async Task The_first_write_of_a_register_that_never_had_movements_builds_its_totals()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore();
        await using var session = await store.OpenSessionAsync(Ct);
        var nomenclature = Guid.NewGuid();
        Expression<Func<BatchStockMovement, bool>> central = x => x.Store == "central" && x.Nomenclature == nomenclature;

        // The register starts over, as a new one does.
        await ExecuteAsync(session, "DELETE FROM \"reg\".\"batch_stock\"");
        await ExecuteAsync(session, "DELETE FROM \"reg\".\"batch_stock_totals\"");

        await session.WriteAsync(TestSupport.BatchStock(store.Local(2026, 3, 10, 10, 0), Guid.NewGuid(), TestSupport.BatchIncome("central", nomenclature, 3m)), Ct);

        var rows = await session.QueryAsync<DailyTotalsRow>(new SqlStatement(
            "SELECT \"period\", \"store\", \"nomenclature\", \"quantity\" FROM \"reg\".\"batch_stock_totals\" WHERE \"nomenclature\" = @p ORDER BY \"period\"",
            [new NpgsqlParameter("@p", nomenclature)]), Ct);
        Assert.Equal(new[] { store.Local(2026, 3, 11), store.Local(2026, 3, 12) }, rows.Take(2).Select(row => row.Period).ToArray());
        Assert.Equal(3m, Assert.Single(await session.BalanceAsync<BatchStockMovement>(store.Local(2026, 3, 11), central, cancellationToken: Ct)).Quantity);
    }

    [Fact]
    public async Task A_recalculation_from_an_interval_rebuilds_the_totals_from_it_and_leaves_the_earlier_ones()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore();
        await using var session = await store.OpenSessionAsync(Ct);
        var (warehouse, lenses) = await TenLensesInJanuaryAsync(store, session);
        await WriteAsync(session, store.Local(2026, 2, 10), TestSupport.MonthlyExpense(warehouse, lenses, 4m, 40m));

        // Movements changed without the library leave their rows wrong, as two wrong rows stand for here.
        await ExecuteAsync(session, "UPDATE \"reg\".\"monthly_stock_totals\" SET \"quantity\" = 77 WHERE \"warehouse\" = @p AND \"period\" = @p1",
            new NpgsqlParameter("@p", warehouse), new NpgsqlParameter("@p1", store.Local(2026, 2, 1).ToUniversalTime()));
        await ExecuteAsync(session, "UPDATE \"reg\".\"monthly_stock_totals\" SET \"quantity\" = 99 WHERE \"warehouse\" = @p AND \"period\" = @p1",
            new NpgsqlParameter("@p", warehouse), new NpgsqlParameter("@p1", store.Local(2026, 3, 1).ToUniversalTime()));

        await session.RecalculateTotalsAsync<MonthlyStockMovement>(store.Local(2026, 3, 1), Ct);

        var rows = await TotalsAsync(session, warehouse);
        Assert.Equal(77m, rows.Single(row => row.Period == store.Local(2026, 2, 1)).Quantity);
        Assert.Equal(6m, rows.Single(row => row.Period == store.Local(2026, 3, 1)).Quantity);

        await session.RecalculateTotalsAsync<MonthlyStockMovement>(cancellationToken: Ct);

        Assert.Equal(10m, (await TotalsAsync(session, warehouse)).Single(row => row.Period == store.Local(2026, 2, 1)).Quantity);
    }

    [Fact]
    public async Task A_recalculation_of_a_register_without_totals_is_rejected()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore();
        await using var session = await store.OpenSessionAsync(Ct);

        Assert.Contains("keeps no totals",
            (await Assert.ThrowsAsync<InvalidOperationException>(() => session.RecalculateTotalsAsync<StockMovement>(cancellationToken: Ct))).Message);
    }

    [Fact]
    public async Task Many_sessions_write_one_combination_at_the_same_time()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore();
        await using var session = await store.OpenSessionAsync(Ct);
        var (warehouse, lenses) = await TenLensesInJanuaryAsync(store, session);

        await Task.WhenAll(Enumerable.Range(0, 12).Select(async _ =>
        {
            await using var writer = await store.OpenSessionAsync(Ct);
            await writer.WriteAsync(TestSupport.MonthlyStock(DateTimeOffset.UtcNow, Guid.NewGuid(), TestSupport.MonthlyIncome(warehouse, lenses, 1m, 1m)), Ct);
        }));

        Assert.Equal(22m, Assert.Single(await BalanceAsync(session, DateTimeOffset.UtcNow.AddMinutes(1), warehouse)).Quantity);
        Assert.Equal(22m, Assert.Single(await BalanceAsync(session, Horizon(store), warehouse)).Quantity);
    }

    [Fact]
    public async Task A_write_in_a_transaction_of_another_isolation_level_is_rejected_before_the_database_is_touched()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore();
        await using var session = await store.OpenSessionAsync(Ct);
        var recorder = Guid.NewGuid();
        await session.BeginTransactionAsync(IsolationLevel.RepeatableRead, Ct);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => session.WriteAsync(
            TestSupport.MonthlyStock(store.Local(2026, 1, 10), recorder, TestSupport.MonthlyIncome(Guid.NewGuid(), Guid.NewGuid(), 1m, 1m)), Ct));

        Assert.Contains("isolation level ReadCommitted", error.Message);
        await session.RollbackAsync(Ct);
        Assert.Empty(await session.RecordsAsync<MonthlyStockMovement>(x => x.Recorder == recorder, Ct));
    }

    [Fact]
    public async Task A_write_waits_until_a_recalculation_of_the_register_ends()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore();
        await using var session = await store.OpenSessionAsync(Ct);
        var (warehouse, lenses) = await TenLensesInJanuaryAsync(store, session);

        // A recalculation holds the totals table, as this transaction stands for.
        await using var recalculating = await store.OpenSessionAsync(Ct);
        await recalculating.BeginTransactionAsync(IsolationLevel.ReadCommitted, Ct);
        await ExecuteAsync(recalculating, "LOCK TABLE \"reg\".\"monthly_stock_totals\" IN EXCLUSIVE MODE");
        var writing = WriteInBackgroundAsync();
        await Task.Delay(TimeSpan.FromMilliseconds(500), Ct);
        Assert.False(writing.IsCompleted);

        await recalculating.CommitAsync(Ct);
        await writing;

        Assert.Equal(10m, Assert.Single(await BalanceAsync(session, store.Local(2026, 2, 1), warehouse)).Quantity);
        Assert.Equal(15m, Assert.Single(await BalanceAsync(session, Horizon(store), warehouse)).Quantity);

        async Task WriteInBackgroundAsync()
        {
            await using var writer = await store.OpenSessionAsync(Ct);
            await writer.WriteAsync(TestSupport.MonthlyStock(DateTimeOffset.UtcNow, Guid.NewGuid(), TestSupport.MonthlyIncome(warehouse, lenses, 5m, 50m)), Ct);
        }
    }

    [Fact]
    public async Task A_write_of_the_day_before_the_zone_skips_midnight_is_carried_to_that_day()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        // In Cairo the clocks go forward at midnight on 24 April 2026, and that midnight is on no clock: a write the evening before opens the interval that starts there.
        await using var store = fixture.CreateStore(timeZone: TimeZoneInfo.FindSystemTimeZoneById("Africa/Cairo"));
        await using var session = await store.OpenSessionAsync(Ct);
        var nomenclature = Guid.NewGuid();
        var shop = $"cairo-{Guid.NewGuid():N}";
        Expression<Func<BatchStockMovement, bool>> mine = x => x.Store == shop && x.Nomenclature == nomenclature;
        await session.WriteAsync(TestSupport.BatchStock(store.Local(2026, 4, 23, 20, 0, 0), Guid.NewGuid(), TestSupport.BatchIncome(shop, nomenclature, 5m)), Ct);

        // The start of the 24th is the moment the clocks were put forward, and the income of the evening before is in the totals of that day and of the day after.
        Assert.Empty(await session.BalanceAsync<BatchStockMovement>(store.Local(2026, 4, 23), mine, cancellationToken: Ct));
        Assert.Equal(5m, Assert.Single(await session.BalanceAsync<BatchStockMovement>(store.Local(2026, 4, 24), mine, cancellationToken: Ct)).Quantity);
        Assert.Equal(5m, Assert.Single(await session.BalanceAsync<BatchStockMovement>(store.Local(2026, 4, 25), mine, cancellationToken: Ct)).Quantity);
    }

    [Fact]
    public async Task A_balance_after_a_recalculation_and_a_write_is_read_from_the_totals_on_the_rules_of_the_zone_as_PostgreSQL_keeps_them()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        // PostgreSQL keeps Asuncion at UTC-3 from October of 2024 on, where data that knows nothing of that reads UTC-4 in June. A rounding
        // on that data looks for the rows of a recalculation an hour later than PostgreSQL stands them and finds none, so that every balance
        // sums the movements. A write then puts rows at the midnight of that data, with its difference alone, and a balance finds the write
        // alone: 2 on hand where 14 are.
        await using var store = fixture.CreateStore(timeZone: TimeZoneInfo.FindSystemTimeZoneById("America/Asuncion"));
        await using var session = await store.OpenSessionAsync(Ct);
        var nomenclature = Guid.NewGuid();
        var shop = $"asuncion-{Guid.NewGuid():N}";
        Expression<Func<BatchStockMovement, bool>> mine = x => x.Store == shop && x.Nomenclature == nomenclature;
        await session.WriteAsync(TestSupport.BatchStock(store.Local(2026, 6, 10), Guid.NewGuid(), TestSupport.BatchIncome(shop, nomenclature, 5m)), Ct);
        await session.WriteAsync(TestSupport.BatchStock(store.Local(2026, 6, 12), Guid.NewGuid(), TestSupport.BatchIncome(shop, nomenclature, 7m)), Ct);
        await session.RecalculateTotalsAsync<BatchStockMovement>(cancellationToken: Ct);

        Assert.Equal(12m, Assert.Single(await session.BalanceAsync<BatchStockMovement>(store.Local(2026, 6, 21), mine, cancellationToken: Ct)).Quantity);

        await session.WriteAsync(TestSupport.BatchStock(store.Local(2026, 6, 20), Guid.NewGuid(), TestSupport.BatchIncome(shop, nomenclature, 2m)), Ct);

        // The rows of the recalculation and of the write stand on one midnight, and the balance is the whole of them.
        Assert.Equal(14m, Assert.Single(await session.BalanceAsync<BatchStockMovement>(store.Local(2026, 6, 21), mine, cancellationToken: Ct)).Quantity);
    }

    // January: 10 lenses come in. February: 4 go out, and 5 frames come in. March: 6 lenses go out.
    private static async Task<Goods> WriteGoodsAsync(InfobaseStore store, InfobaseSession session)
    {
        var goods = new Goods(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        await WriteAsync(session, store.Local(2026, 1, 10), TestSupport.MonthlyIncome(goods.Warehouse, goods.Lenses, 10m, 100m));
        await WriteAsync(session, store.Local(2026, 2, 10), TestSupport.MonthlyExpense(goods.Warehouse, goods.Lenses, 4m, 40m));
        await WriteAsync(session, store.Local(2026, 3, 10), TestSupport.MonthlyExpense(goods.Warehouse, goods.Lenses, 6m, 60m));
        await WriteAsync(session, store.Local(2026, 2, 10), TestSupport.MonthlyIncome(goods.Warehouse, goods.Frames, 5m, 50m));
        await session.RecalculateTotalsAsync<MonthlyStockMovement>(cancellationToken: Ct);
        return goods;
    }

    private static async Task<(Guid Warehouse, Guid Lenses)> TenLensesInJanuaryAsync(InfobaseStore store, InfobaseSession session)
    {
        var warehouse = Guid.NewGuid();
        var lenses = Guid.NewGuid();
        await WriteAsync(session, store.Local(2026, 1, 10), TestSupport.MonthlyIncome(warehouse, lenses, 10m, 100m));
        await session.RecalculateTotalsAsync<MonthlyStockMovement>(cancellationToken: Ct);
        return (warehouse, lenses);
    }

    private static Task WriteAsync(InfobaseSession session, DateTimeOffset period, params MonthlyStockMovement[] records) =>
        session.WriteAsync(TestSupport.MonthlyStock(period, Guid.NewGuid(), records), Ct);

    private static Task<IReadOnlyList<MonthlyStockMovement>> BalanceAsync(InfobaseSession session, DateTimeOffset moment, Guid warehouse) =>
        session.BalanceAsync<MonthlyStockMovement>(moment, x => x.Warehouse == warehouse, cancellationToken: Ct);

    private static Task<IReadOnlyList<MonthlyTotalsRow>> TotalsAsync(InfobaseSession session, Guid warehouse) =>
        session.QueryAsync<MonthlyTotalsRow>(new SqlStatement("""
            SELECT "period", "warehouse", "nomenclature", "quantity", "amount" FROM "reg"."monthly_stock_totals"
            WHERE "warehouse" = @p
            ORDER BY "period", "nomenclature"
            """, [new NpgsqlParameter("@p", warehouse)]), Ct);

    private static Task<IReadOnlyList<DailyTotalsRow>> DailyTotalsAsync(InfobaseSession session, Guid nomenclature) =>
        session.QueryAsync<DailyTotalsRow>(new SqlStatement("""
            SELECT "period", "store", "nomenclature", "quantity" FROM "reg"."batch_stock_totals"
            WHERE "nomenclature" = @p
            ORDER BY "period"
            """, [new NpgsqlParameter("@p", nomenclature)]), Ct);

    /// <summary>The start of the interval after the current one: the horizon the totals are kept to.</summary>
    private static DateTimeOffset Horizon(InfobaseStore store) => Horizon(store, RegisterPeriodicity.Month);

    private static DateTimeOffset DayHorizon(InfobaseStore store) => Horizon(store, RegisterPeriodicity.Day);

    private static DateTimeOffset Horizon(InfobaseStore store, RegisterPeriodicity periodicity) =>
        RegisterPeriod.Next(periodicity, RegisterPeriod.Normalize(periodicity, DateTimeOffset.UtcNow, store.Zone), store.Zone)
            ?? throw new InvalidOperationException("No interval of the clock follows the current one.");

    private static List<DateTimeOffset> Intervals(InfobaseStore store, DateTimeOffset from, DateTimeOffset to)
    {
        var intervals = new List<DateTimeOffset>();
        for (var interval = RegisterPeriod.Normalize(RegisterPeriodicity.Month, from, store.Zone); interval <= to;
             interval = RegisterPeriod.Next(RegisterPeriodicity.Month, interval, store.Zone)
                 ?? throw new InvalidOperationException("No interval of the clock follows."))
        {
            intervals.Add(interval);
        }

        return intervals;
    }

    private static async Task ExecuteAsync(InfobaseSession session, string sql, params NpgsqlParameter[] parameters)
    {
        await using var command = new SqlStatement(sql, parameters).ToCommand(session.Connection, session.Transaction);
        await command.ExecuteNonQueryAsync(Ct);
    }

    private sealed record Goods(Guid Warehouse, Guid Lenses, Guid Frames);
}
