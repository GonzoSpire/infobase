using Infobase.IntegrationTests.Support;
using Infobase.Registers;
using Infobase.Tests.Samples;
using Xunit;

namespace Infobase.IntegrationTests;

// Every test keeps to values of its own: the tables are shared.
[Collection(PostgresFixture.CollectionName)]
public sealed class CustomColumnNameTests(PostgresFixture fixture)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_record_is_read_back_through_the_names_of_its_columns()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore();
        await using var session = await store.OpenSessionAsync(Ct);
        var day = store.Local(2026, 3, 15);
        var token = Guid.NewGuid().ToString("N");
        var euro = "EUR-" + token;
        var dollar = "USD-" + token;
        await session.WriteAsync(TestSupport.Rates(
            TestSupport.Rate(day, euro, 3.4m), TestSupport.Rate(day.AddDays(1), euro, 3.6m), TestSupport.Rate(day, dollar, 3.1m)), Ct);

        var records = await session.RecordsAsync<Rate>(x => x.Currency == euro, Ct);
        var latest = await session.SliceLastAsync<Rate>(RegisterMoment.At(day.AddDays(1).AddHours(12)), x => x.Currency == euro, Ct);

        Assert.Equal(new[] { (day, 3.4m), (day.AddDays(1), 3.6m) }, records.Select(record => (record.Period, record.Value)).ToArray());
        var last = Assert.Single(latest);
        Assert.Equal((euro, 3.6m), (last.Currency, last.Value));
    }

    [Fact]
    public async Task The_totals_of_a_register_with_names_of_its_own_are_corrected_from_what_is_stored()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore();
        await using var session = await store.OpenSessionAsync(Ct);
        var dealer = Guid.NewGuid();
        var goods = Guid.NewGuid();
        var otherDealer = Guid.NewGuid();
        var otherGoods = Guid.NewGuid();
        var recorder = Guid.NewGuid();
        var day = store.Local(2026, 3, 15);
        await session.WriteAsync(TestSupport.DealerStock(day, recorder,
            TestSupport.DealerIncome(dealer, goods, 10m), TestSupport.DealerIncome(otherDealer, otherGoods, 5m)), Ct);
        await session.RecalculateTotalsAsync<DealerStockMovement>(cancellationToken: Ct);

        var balance = Assert.Single(await session.BalanceAsync<DealerStockMovement>(day.AddDays(1), x => x.Warehouse == dealer, cancellationToken: Ct));

        Assert.Equal((dealer, goods, 10m), (balance.Warehouse, balance.Nomenclature, balance.Quantity));

        // The set of the recorder is written again: the difference is counted from what is stored, through the names of the columns.
        await session.WriteAsync(TestSupport.DealerStock(day, recorder, TestSupport.DealerIncome(dealer, goods, 7m)), Ct);

        var after = await session.BalanceAsync<DealerStockMovement>(day.AddDays(1), x => x.Warehouse == dealer, cancellationToken: Ct);
        Assert.Equal(7m, Assert.Single(after).Quantity);
        Assert.Empty(await session.BalanceAsync<DealerStockMovement>(day.AddDays(1), x => x.Warehouse == otherDealer, cancellationToken: Ct));
    }

    [Fact]
    public async Task A_row_class_is_filled_by_the_names_of_the_columns()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore();
        await using var session = await store.OpenSessionAsync(Ct);
        var dealer = Guid.NewGuid();
        var goods = Guid.NewGuid();
        var day = store.Local(2026, 3, 15);
        await session.WriteAsync(TestSupport.DealerStock(day, Guid.NewGuid(), TestSupport.DealerIncome(dealer, goods, 10m)), Ct);

        // A row class has no register to tell where a field is stored: its properties go by the names of the columns.
        var rows = await session.TurnoversAsync<DealerStockMovement, DealerTurnoverRow>(
            day, day.AddDays(1), TurnoverPeriodicity.None, x => x.Warehouse == dealer, cancellationToken: Ct);

        var row = Assert.Single(rows);
        Assert.Equal((dealer, goods, 10m, 0m), (row.Dealer, row.Goods, row.QtyIncome, row.QtyExpense));
    }
}
