using Infobase.Registers;
using Infobase.Tests.Samples;

namespace Infobase.Tests;

public sealed class TotalsDiffTests
{
    private static readonly RegisterZone Utc = Zones.Fixed(TimeSpan.Zero);

    private static readonly RegisterDefinition Register = RegisterTypeInspector.Inspect(typeof(MonthlyStockMovement));

    private static readonly Guid East = Guid.NewGuid();

    private static readonly Guid West = Guid.NewGuid();

    private static readonly Guid Lenses = Guid.NewGuid();

    private static readonly DateTimeOffset January10 = new(2026, 1, 10, 12, 0, 0, TimeSpan.Zero);

    private static readonly DateTimeOffset February10 = new(2026, 2, 10, 12, 0, 0, TimeSpan.Zero);

    private static readonly DateTimeOffset February1 = new(2026, 2, 1, 0, 0, 0, TimeSpan.Zero);

    private static readonly DateTimeOffset March1 = new(2026, 3, 1, 0, 0, 0, TimeSpan.Zero);

    private static readonly DateTimeOffset April1 = new(2026, 4, 1, 0, 0, 0, TimeSpan.Zero);

    private static readonly DateTimeOffset November15Of9999 = new(9999, 11, 15, 12, 0, 0, TimeSpan.Zero);

    private static readonly DateTimeOffset December15Of9999 = new(9999, 12, 15, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void A_set_that_changes_nothing_changes_no_total()
    {
        var rows = Rows([Income(East, Lenses, January10, 10m, 100m)], [Income(East, Lenses, January10, 10m, 100m)], April1);

        Assert.Empty(rows);
    }

    [Fact]
    public void An_added_record_is_carried_to_every_interval_after_it()
    {
        var rows = Rows([], [Income(East, Lenses, January10, 10m, 100m)], April1);

        Assert.Equal([February1, March1, April1], rows.Select(row => row.Period).ToArray());
        Assert.All(rows, row =>
        {
            Assert.Equal(new object?[] { East, Lenses }, row.Dimensions.ToArray());
            Assert.Equal(new object?[] { 10m, 100m }, row.Deltas.ToArray());
        });
    }

    [Fact]
    public void A_removed_record_is_taken_from_every_interval_after_it()
    {
        var rows = Rows([Income(East, Lenses, January10, 10m, 100m)], [], April1);

        Assert.Equal([February1, March1, April1], rows.Select(row => row.Period).ToArray());
        Assert.All(rows, row => Assert.Equal(new object?[] { -10m, -100m }, row.Deltas.ToArray()));
    }

    [Fact]
    public void A_changed_quantity_adds_the_difference()
    {
        var rows = Rows([Income(East, Lenses, January10, 10m, 100m)], [Income(East, Lenses, January10, 7m, 100m)], April1);

        Assert.All(rows, row => Assert.Equal(new object?[] { -3m, 0m }, row.Deltas.ToArray()));
    }

    [Fact]
    public void A_record_at_the_start_of_an_interval_leaves_the_totals_of_that_interval_alone()
    {
        var rows = Rows([], [Income(East, Lenses, February1, 10m)], April1);

        Assert.Equal([March1, April1], rows.Select(row => row.Period).ToArray());
    }

    [Fact]
    public void A_set_moved_to_another_period_changes_the_intervals_between_the_two()
    {
        var rows = Rows([Income(East, Lenses, January10, 10m)], [Income(East, Lenses, February10, 10m)], April1);

        // February opens after the old record and before the new one; the later intervals cancel out.
        var row = Assert.Single(rows);
        Assert.Equal((February1, -10m), (row.Period, row.Deltas[0]));
    }

    [Fact]
    public void The_horizon_ends_the_intervals()
    {
        var rows = Rows([], [Income(East, Lenses, January10, 10m)], March1);

        Assert.Equal([February1, March1], rows.Select(row => row.Period).ToArray());
    }

    [Fact]
    public void A_record_in_the_last_interval_of_the_clock_changes_no_total()
    {
        // No interval of the clock follows December 9999: there is nothing to carry the record to, whatever the horizon.
        var rows = Rows([], [Income(East, Lenses, December15Of9999, 10m)], DateTimeOffset.MaxValue);

        Assert.Empty(rows);
    }

    [Fact]
    public void A_record_before_the_last_interval_is_carried_to_that_interval_alone()
    {
        var rows = Rows([], [Income(East, Lenses, November15Of9999, 10m)], DateTimeOffset.MaxValue);

        // In UTC the first of January 10000 lies past the clock: December 9999 is the last interval.
        Assert.Equal([new DateTimeOffset(9999, 12, 1, 0, 0, 0, TimeSpan.Zero)], rows.Select(row => row.Period).ToArray());
    }

    [Fact]
    public void Every_combination_of_dimensions_changes_its_own_rows()
    {
        var rows = Rows([], [Income(East, Lenses, January10, 10m), Income(West, Lenses, January10, 4m), Expense(East, Lenses, February10, 1m)], April1);

        // The rows go by interval, then by the values of the dimensions.
        Assert.Equal(
            new[] { (February1, East, 10m), (February1, West, 4m), (March1, East, 9m), (March1, West, 4m), (April1, East, 9m), (April1, West, 4m) }
                .OrderBy(row => row.Item1).ThenBy(row => row.Item2).ToArray(),
            rows.Select(row => (row.Period, (Guid)row.Dimensions[0]!, (decimal)row.Deltas[0]!)).ToArray());
    }

    [Fact]
    public void The_rows_are_ordered_by_interval_and_by_dimensions_whatever_the_order_of_the_set()
    {
        var first = East.CompareTo(West) < 0 ? East : West;
        var last = first == East ? West : East;

        var rows = Rows([], [Income(last, Lenses, January10, 1m), Income(first, Lenses, January10, 1m)], March1);

        Assert.Equal(
            new[] { (February1, first), (February1, last), (March1, first), (March1, last) },
            rows.Select(row => (row.Period, (Guid)row.Dimensions[0]!)).ToArray());
    }

    private static List<TotalsRowChange> Rows(MonthlyStockMovement[] stored, MonthlyStockMovement[] written, DateTimeOffset horizon) =>
        TotalsDiff.Rows(Register, Utc, stored, written, horizon);

    private static MonthlyStockMovement Income(Guid warehouse, Guid nomenclature, DateTimeOffset period, decimal quantity, decimal amount = 0m) =>
        new() { Period = period, Movement = MovementType.Income, Warehouse = warehouse, Nomenclature = nomenclature, Quantity = quantity, Amount = amount };

    private static MonthlyStockMovement Expense(Guid warehouse, Guid nomenclature, DateTimeOffset period, decimal quantity) =>
        new() { Period = period, Movement = MovementType.Expense, Warehouse = warehouse, Nomenclature = nomenclature, Quantity = quantity };
}
