using Infobase;
using Infobase.Registers;
using Infobase.Tests.Samples;
using Npgsql;

namespace Infobase.IntegrationTests.Support;

/// <summary>Sample registers written as sets, moments on the wall clock of the time zone of the store, and the ending of the writes a test leaves in flight.</summary>
public static class TestSupport
{
    /// <summary>
    /// A moment of the time zone of the store as PostgreSQL keeps it, whatever the time zone of
    /// the machine is and whatever the data of .NET says of the zone.
    /// </summary>
    public static DateTimeOffset Local(this InfobaseStore store, int year, int month, int day, int hour = 0, int minute = 0, int second = 0) =>
        store.Zone.ToMoment(new DateTime(year, month, day, hour, minute, second, DateTimeKind.Unspecified));

    /// <summary>
    /// Ends the writes a test started as tasks, whatever came of the test itself: a session that
    /// disposes under a write still running races the closing of its connection, and Npgsql answers
    /// the race with a desync of the protocol that would hide the failure of the test. The source
    /// the writes carry is cancelled first, so that a write the test stopped waiting for ends at
    /// once and not at the command timeout of Npgsql; what a write cancelled or refused this way
    /// throws stands behind what the test itself threw.
    /// </summary>
    public static async Task EndAsync(CancellationTokenSource cancellation, params Task[] writes)
    {
        cancellation.Cancel();
        try
        {
            await Task.WhenAll(writes);
        }
        catch
        {
            // A write that the cancel or the refusal of the test ended is its consequence, never its cause.
        }
    }

    /// <summary>
    /// Waits until as many backends as given wait for the lock of a series, of a code or of a
    /// number, or fails ten seconds later: the tests of two sessions start their writes together
    /// and go on when both wait.
    /// </summary>
    public static async Task WaitUntilWaitingForALockAsync(InfobaseSession session, int count)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        while (true)
        {
            await using var waiting = new NpgsqlCommand(
                "SELECT count(*) FROM pg_stat_activity WHERE \"wait_event_type\" = 'Lock' AND \"query\" LIKE 'SELECT pg_advisory_xact_lock%'",
                session.Connection);
            if ((long)(await waiting.ExecuteScalarAsync(timeout.Token))! >= count)
            {
                return;
            }

            await Task.Delay(50, timeout.Token);
        }
    }

    /// <summary>A record set of any sample register for a posting: the posting gives it its recorder and the periods it names none.</summary>
    public static RegisterSet<T> Movements<T>(params T[] records)
        where T : InformationRecord
        => Set(records);

    public static DocumentStockMovement DocumentIncome(Guid warehouse, Guid nomenclature, decimal quantity) =>
        new() { Movement = MovementType.Income, Warehouse = warehouse, Nomenclature = nomenclature, Quantity = quantity };

    public static DocumentSale Sale(Guid warehouse, decimal quantity) =>
        new() { Warehouse = warehouse, Quantity = quantity };

    public static DocumentReserve Reserve(Guid warehouse, Guid nomenclature, decimal quantity) =>
        new() { Warehouse = warehouse, Nomenclature = nomenclature, Quantity = quantity };

    public static Price Price(DateTimeOffset period, Guid nomenclature, Guid priceType, decimal value, string? note = null) =>
        new() { Period = period, Nomenclature = nomenclature, PriceType = priceType, Value = value, Note = note };

    public static RegisterSet<Price> Prices(params Price[] prices) => Set(prices);

    public static RegisterSet<Setting> Settings(params Setting[] settings) => Set(settings);

    public static RegisterSet<DocumentPrice> DocumentPrices(Guid recorder, params DocumentPrice[] records)
    {
        var set = Set(records);
        set.Recorder = recorder;
        return set;
    }

    public static RegisterSet<StockReserve> Reserves(Guid recorder, params StockReserve[] records)
    {
        var set = Set(records);
        set.Recorder = recorder;
        return set;
    }

    public static RegisterSet<StockMovement> Stock(DateTimeOffset period, Guid recorder, params StockMovement[] records)
    {
        var set = Set(records);
        set.Period = period;
        set.Recorder = recorder;
        return set;
    }

    public static RegisterSet<Sale> Sales(DateTimeOffset period, Guid recorder, params Sale[] sales)
    {
        var set = Set(sales);
        set.Period = period;
        set.Recorder = recorder;
        return set;
    }

    public static RegisterSet<Rate> Rates(params Rate[] rates) => Set(rates);

    public static Rate Rate(DateTimeOffset period, string currency, decimal value) => new() { Period = period, Currency = currency, Value = value };

    public static RegisterSet<DealerStockMovement> DealerStock(DateTimeOffset period, Guid recorder, params DealerStockMovement[] records)
    {
        var set = Set(records);
        set.Period = period;
        set.Recorder = recorder;
        return set;
    }

    public static DealerStockMovement DealerIncome(Guid dealer, Guid goods, decimal quantity) =>
        new() { Movement = MovementType.Income, Warehouse = dealer, Nomenclature = goods, Quantity = quantity };

    public static RegisterSet<MonthlyStockMovement> MonthlyStock(DateTimeOffset period, Guid recorder, params MonthlyStockMovement[] records)
    {
        var set = Set(records);
        set.Period = period;
        set.Recorder = recorder;
        return set;
    }

    public static RegisterSet<BatchStockMovement> BatchStock(DateTimeOffset period, Guid recorder, params BatchStockMovement[] records)
    {
        var set = Set(records);
        set.Period = period;
        set.Recorder = recorder;
        return set;
    }

    public static RegisterSet<TillMovement> Till(DateTimeOffset period, Guid recorder, params TillMovement[] records)
    {
        var set = Set(records);
        set.Period = period;
        set.Recorder = recorder;
        return set;
    }

    public static TillMovement TillIncome(decimal amount) => new() { Movement = MovementType.Income, Amount = amount };

    public static TillMovement TillExpense(decimal amount) => new() { Movement = MovementType.Expense, Amount = amount };

    public static MonthlyStockMovement MonthlyIncome(Guid warehouse, Guid nomenclature, decimal quantity, decimal amount) =>
        new() { Movement = MovementType.Income, Warehouse = warehouse, Nomenclature = nomenclature, Quantity = quantity, Amount = amount };

    public static MonthlyStockMovement MonthlyExpense(Guid warehouse, Guid nomenclature, decimal quantity, decimal amount) =>
        new() { Movement = MovementType.Expense, Warehouse = warehouse, Nomenclature = nomenclature, Quantity = quantity, Amount = amount };

    public static BatchStockMovement BatchIncome(string store, Guid nomenclature, decimal quantity) =>
        new() { Movement = MovementType.Income, Store = store, Nomenclature = nomenclature, Quantity = quantity };

    public static BatchStockMovement BatchExpense(string store, Guid nomenclature, decimal quantity) =>
        new() { Movement = MovementType.Expense, Store = store, Nomenclature = nomenclature, Quantity = quantity };

    public static StockMovement Income(Guid warehouse, Guid nomenclature, decimal quantity, decimal amount) =>
        new() { Movement = MovementType.Income, Warehouse = warehouse, Nomenclature = nomenclature, Quantity = quantity, Amount = amount };

    public static StockMovement Expense(Guid warehouse, Guid nomenclature, decimal quantity, decimal amount) =>
        new() { Movement = MovementType.Expense, Warehouse = warehouse, Nomenclature = nomenclature, Quantity = quantity, Amount = amount };

    private static RegisterSet<T> Set<T>(IEnumerable<T> records)
        where T : InformationRecord
    {
        var set = new RegisterSet<T>();
        set.Records.AddRange(records);
        return set;
    }
}
