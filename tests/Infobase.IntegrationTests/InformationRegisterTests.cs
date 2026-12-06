using System.Linq.Expressions;
using Infobase.IntegrationTests.Support;
using Infobase.Registers;
using Infobase.Tests.Samples;
using Xunit;

namespace Infobase.IntegrationTests;

// Every test shares its tables with the others and the same dates: a query is always narrowed
// to the dimensions of the test, as a real one is.
[Collection(PostgresFixture.CollectionName)]
public sealed class InformationRegisterTests(PostgresFixture fixture)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task An_independent_record_replaces_the_stored_one_with_the_same_key()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore();
        await using var session = await store.OpenSessionAsync(Ct);
        var nomenclature = Guid.NewGuid();
        var priceType = Guid.NewGuid();
        var day = store.Local(2026, 3, 15);

        await session.WriteAsync(TestSupport.Prices(TestSupport.Price(day, nomenclature, priceType, 100m)), Ct);
        // Another time of the same day: the same key.
        await session.WriteAsync(TestSupport.Prices(TestSupport.Price(day.AddHours(11), nomenclature, priceType, 120m)), Ct);

        var record = Assert.Single(await session.RecordsAsync<Price>(x => x.Nomenclature == nomenclature, Ct));

        Assert.Equal(120m, record.Value);
    }

    [Fact]
    public async Task SliceLast_answers_the_latest_record_before_the_moment()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore();
        await using var session = await store.OpenSessionAsync(Ct);
        var nomenclature = Guid.NewGuid();
        var priceType = Guid.NewGuid();
        var first = store.Local(2026, 3, 10);
        var second = first.AddDays(1);
        var third = first.AddDays(2);
        var fourth = first.AddDays(3);
        Expression<Func<Price, bool>> mine = x => x.Nomenclature == nomenclature;
        await session.WriteAsync(TestSupport.Prices(TestSupport.Price(first, nomenclature, priceType, 100m)), Ct);
        await session.WriteAsync(TestSupport.Prices(TestSupport.Price(third, nomenclature, priceType, 150m)), Ct);

        Assert.Equal(100m, Assert.Single(await session.SliceLastAsync<Price>(second.AddHours(12), mine, Ct)).Value);
        Assert.Equal(150m, Assert.Single(await session.SliceLastAsync<Price>(fourth.AddHours(12), mine, Ct)).Value);
        // A date without time is the start of that day: its record is still ahead.
        Assert.Equal(100m, Assert.Single(await session.SliceLastAsync<Price>(third, mine, Ct)).Value);
        Assert.Empty(await session.SliceLastAsync<Price>(first, mine, Ct));
    }

    [Fact]
    public async Task SliceFirst_answers_the_earliest_record_from_the_moment()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore();
        await using var session = await store.OpenSessionAsync(Ct);
        var nomenclature = Guid.NewGuid();
        var priceType = Guid.NewGuid();
        var first = store.Local(2026, 3, 10);
        var third = first.AddDays(2);
        Expression<Func<Price, bool>> mine = x => x.Nomenclature == nomenclature;
        await session.WriteAsync(TestSupport.Prices(TestSupport.Price(first, nomenclature, priceType, 100m)), Ct);
        await session.WriteAsync(TestSupport.Prices(TestSupport.Price(third, nomenclature, priceType, 150m)), Ct);

        Assert.Equal(150m, Assert.Single(await session.SliceFirstAsync<Price>(first.AddDays(1).AddHours(12), mine, Ct)).Value);
        Assert.Equal(100m, Assert.Single(await session.SliceFirstAsync<Price>(first, mine, Ct)).Value);
        Assert.Empty(await session.SliceFirstAsync<Price>(third.AddHours(1), mine, Ct));
    }

    [Fact]
    public async Task The_period_of_a_record_is_rounded_to_the_periodicity()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore();
        await using var session = await store.OpenSessionAsync(Ct);
        var nomenclature = Guid.NewGuid();
        var day = store.Local(2026, 3, 15);

        await session.WriteAsync(TestSupport.Prices(TestSupport.Price(day.AddHours(10).AddMinutes(30), nomenclature, Guid.NewGuid(), 1m)), Ct);

        Assert.Equal(day, Assert.Single(await session.RecordsAsync<Price>(x => x.Nomenclature == nomenclature, Ct)).Period);
    }

    [Fact]
    public async Task A_condition_leaves_only_the_matching_records_in_the_slice()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore();
        await using var session = await store.OpenSessionAsync(Ct);
        var priceType = Guid.NewGuid();
        var cheap = Guid.NewGuid();
        var dear = Guid.NewGuid();
        var day = store.Local(2026, 3, 15);
        await session.WriteAsync(TestSupport.Prices(
            TestSupport.Price(day, cheap, priceType, 100m), TestSupport.Price(day, dear, priceType, 200m)), Ct);
        var dearOnly = new[] { dear };

        // The records are of that day: the slice is asked for the start of the next one.
        var nextDay = day.AddDays(1);

        var byDimension = await session.SliceLastAsync<Price>(nextDay, x => x.PriceType == priceType && x.Nomenclature == cheap, Ct);
        var byResource = await session.SliceLastAsync<Price>(nextDay, x => x.PriceType == priceType && x.Value > 150m, Ct);
        var byList = await session.SliceLastAsync<Price>(nextDay, x => dearOnly.Contains(x.Nomenclature), Ct);
        var byNothing = await session.SliceLastAsync<Price>(nextDay, x => Array.Empty<Guid>().Contains(x.Nomenclature), Ct);

        Assert.Equal(cheap, Assert.Single(byDimension).Nomenclature);
        Assert.Equal(dear, Assert.Single(byResource).Nomenclature);
        Assert.Equal(dear, Assert.Single(byList).Nomenclature);
        Assert.Empty(byNothing);
    }

    [Fact]
    public async Task A_requisite_that_is_null_is_stored_and_tested()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore();
        await using var session = await store.OpenSessionAsync(Ct);
        var priceType = Guid.NewGuid();
        var silent = Guid.NewGuid();
        var noted = Guid.NewGuid();
        var day = store.Local(2026, 3, 15);
        // Unique per run: the tables keep the records of the earlier runs.
        var token = Guid.NewGuid().ToString("N")[..8];
        await session.WriteAsync(TestSupport.Prices(
            TestSupport.Price(day, silent, priceType, 1m), TestSupport.Price(day, noted, priceType, 2m, "hit 50% " + token)), Ct);

        var nextDay = day.AddDays(1);

        Assert.Equal(noted, Assert.Single(await session.SliceLastAsync<Price>(nextDay, x => x.PriceType == priceType && x.Note != null, Ct)).Nomenclature);
        Assert.Equal(silent, Assert.Single(await session.SliceLastAsync<Price>(nextDay, x => x.PriceType == priceType && x.Note == null, Ct)).Nomenclature);
        Assert.Equal(noted, Assert.Single(await session.SliceLastAsync<Price>(nextDay, x => x.Note!.StartsWith("hit 50% " + token), Ct)).Nomenclature);
        Assert.Equal(noted, Assert.Single(await session.SliceLastAsync<Price>(nextDay, x => x.Note!.Contains("50% " + token), Ct)).Nomenclature);
    }

    [Fact]
    public async Task The_filter_of_a_set_deletes_the_matching_stored_records_first()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore();
        await using var session = await store.OpenSessionAsync(Ct);
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        var firstType = Guid.NewGuid();
        var secondType = Guid.NewGuid();
        var day = store.Local(2026, 3, 15);
        await session.WriteAsync(TestSupport.Prices(
            TestSupport.Price(day, first, firstType, 1m), TestSupport.Price(day, first, secondType, 2m), TestSupport.Price(day, second, firstType, 3m)), Ct);
        var set = TestSupport.Prices(TestSupport.Price(day, second, firstType, 30m));
        set.Filter = x => x.PriceType == firstType;

        await session.WriteAsync(set, Ct);

        var records = await session.RecordsAsync<Price>(x => x.PriceType == firstType || x.PriceType == secondType, Ct);
        Assert.Equal(2, records.Count);
        Assert.Equal(2m, Assert.Single(records, record => record.Nomenclature == first).Value);
        Assert.Equal(30m, Assert.Single(records, record => record.Nomenclature == second).Value);
    }

    [Fact]
    public async Task A_register_without_periodicity_keeps_one_record_per_dimensions()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore();
        await using var session = await store.OpenSessionAsync(Ct);
        var key = "currency-" + Guid.NewGuid().ToString("N");
        await session.WriteAsync(TestSupport.Settings(new Setting { Key = key, Value = "one" }), Ct);

        await session.WriteAsync(
            TestSupport.Settings(new Setting { Key = key, Value = "two" }, new Setting { Key = key + "-other", Value = "x" }), Ct);

        Assert.Equal("two", Assert.Single(await session.RecordsAsync<Setting>(x => x.Key == key, Ct)).Value);
    }

    [Fact]
    public async Task A_set_of_a_register_without_periodicity_with_two_records_of_one_key_writes_nothing()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore();
        await using var session = await store.OpenSessionAsync(Ct);
        var key = "currency-" + Guid.NewGuid().ToString("N");
        await session.WriteAsync(TestSupport.Settings(new Setting { Key = key, Value = "one" }), Ct);

        var set = TestSupport.Settings(new Setting { Key = key, Value = "two" }, new Setting { Key = key, Value = "three" });
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => session.WriteAsync(set, Ct));

        Assert.Contains("more than one record with the same dimensions", error.Message);
        Assert.Equal("one", Assert.Single(await session.RecordsAsync<Setting>(x => x.Key == key, Ct)).Value);
    }

    [Fact]
    public async Task A_record_with_a_null_dimension_writes_nothing()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore();
        await using var session = await store.OpenSessionAsync(Ct);
        var key = "currency-" + Guid.NewGuid().ToString("N");
        await session.WriteAsync(TestSupport.Settings(new Setting { Key = key, Value = "one" }), Ct);

        var set = TestSupport.Settings(new Setting { Key = key, Value = "two" }, new Setting { Key = null!, Value = "three" });
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => session.WriteAsync(set, Ct));

        Assert.Contains("a dimension of its records cannot be null: 'Key' of record 2 is", error.Message);
        Assert.Equal("one", Assert.Single(await session.RecordsAsync<Setting>(x => x.Key == key, Ct)).Value);
    }

    [Fact]
    public async Task A_record_without_a_period_writes_nothing()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore();
        await using var session = await store.OpenSessionAsync(Ct);
        var nomenclature = Guid.NewGuid();
        var day = store.Local(2026, 3, 15);
        await session.WriteAsync(TestSupport.Prices(TestSupport.Price(day, nomenclature, Guid.NewGuid(), 1m)), Ct);

        var set = TestSupport.Prices(TestSupport.Price(day, nomenclature, Guid.NewGuid(), 2m), new Price { Nomenclature = nomenclature, Value = 3m });
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => session.WriteAsync(set, Ct));

        Assert.Contains("record 2 of the set has no period: set Period of the record", error.Message);
        Assert.Equal(1m, Assert.Single(await session.RecordsAsync<Price>(x => x.Nomenclature == nomenclature, Ct)).Value);
    }

    [Fact]
    public async Task A_record_without_a_period_of_a_recorder_leaves_its_records()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore();
        await using var session = await store.OpenSessionAsync(Ct);
        var recorder = Guid.NewGuid();
        var at = store.Local(2026, 3, 15, 10, 30, 45);
        await session.WriteAsync(TestSupport.DocumentPrices(recorder, new DocumentPrice { Period = at, Nomenclature = Guid.NewGuid(), Value = 5m }), Ct);

        var set = TestSupport.DocumentPrices(recorder, new DocumentPrice { Nomenclature = Guid.NewGuid(), Value = 6m });
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => session.WriteAsync(set, Ct));

        Assert.Contains("record 1 of the set has no period: set Period of the record", error.Message);
        Assert.Equal(5m, Assert.Single(await session.RecordsAsync<DocumentPrice>(x => x.Recorder == recorder, Ct)).Value);
    }

    [Fact]
    public async Task Writing_the_set_of_a_recorder_replaces_its_records()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore();
        await using var session = await store.OpenSessionAsync(Ct);
        var recorder = Guid.NewGuid();
        var nomenclature = Guid.NewGuid();
        var at = store.Local(2026, 3, 15, 10, 30, 45);
        await session.WriteAsync(TestSupport.DocumentPrices(recorder,
            new DocumentPrice { Period = at.AddMilliseconds(678), Nomenclature = nomenclature, Value = 5m },
            new DocumentPrice { Period = at.AddMilliseconds(999), Nomenclature = Guid.NewGuid(), Value = 6m }), Ct);

        var records = await session.RecordsAsync<DocumentPrice>(x => x.Recorder == recorder, Ct);

        Assert.Equal(new[] { 1, 2 }, records.Select(record => record.LineNumber).ToArray());
        Assert.All(records, record => Assert.Equal(at, record.Period));

        await session.WriteAsync(
            TestSupport.DocumentPrices(recorder, new DocumentPrice { Period = at, Nomenclature = nomenclature, Value = 7m }), Ct);

        var single = Assert.Single(await session.RecordsAsync<DocumentPrice>(x => x.Recorder == recorder, Ct));
        Assert.Equal(7m, single.Value);
        Assert.Equal(1, single.LineNumber);
    }

    [Fact]
    public async Task A_write_stays_in_the_transaction_of_the_session()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore();
        await using var session = await store.OpenSessionAsync(Ct);
        var nomenclature = Guid.NewGuid();
        var day = store.Local(2026, 3, 15);

        await session.BeginTransactionAsync(cancellationToken: Ct);
        await session.WriteAsync(TestSupport.Prices(TestSupport.Price(day, nomenclature, Guid.NewGuid(), 1m)), Ct);
        await session.RollbackAsync(Ct);
        Assert.Empty(await session.RecordsAsync<Price>(x => x.Nomenclature == nomenclature, Ct));

        await session.BeginTransactionAsync(cancellationToken: Ct);
        await session.WriteAsync(TestSupport.Prices(TestSupport.Price(day, nomenclature, Guid.NewGuid(), 1m)), Ct);
        await session.CommitAsync(Ct);
        Assert.Single(await session.RecordsAsync<Price>(x => x.Nomenclature == nomenclature, Ct));
    }

    [Fact]
    public async Task Two_sessions_can_write_the_same_key_at_the_same_time()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore();
        await using var first = await store.OpenSessionAsync(Ct);
        await using var second = await store.OpenSessionAsync(Ct);
        var nomenclature = Guid.NewGuid();
        var priceType = Guid.NewGuid();
        var day = store.Local(2026, 3, 15);

        await Task.WhenAll(
            first.WriteAsync(TestSupport.Prices(TestSupport.Price(day, nomenclature, priceType, 1m)), Ct),
            second.WriteAsync(TestSupport.Prices(TestSupport.Price(day, nomenclature, priceType, 2m)), Ct));

        var record = Assert.Single(await second.RecordsAsync<Price>(x => x.Nomenclature == nomenclature, Ct));
        Assert.Contains(record.Value, new[] { 1m, 2m });
    }

    [Fact]
    public async Task A_register_subordinate_to_a_recorder_and_without_periodicity_keeps_the_records_of_its_recorders()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore();
        await using var session = await store.OpenSessionAsync(Ct);
        var warehouse = Guid.NewGuid();
        var nomenclature = Guid.NewGuid();
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();

        await session.WriteAsync(TestSupport.Reserves(first, new StockReserve { Warehouse = warehouse, Nomenclature = nomenclature, Quantity = 3m }), Ct);
        await session.WriteAsync(TestSupport.Reserves(second, new StockReserve { Warehouse = warehouse, Nomenclature = nomenclature, Quantity = 5m }), Ct);
        // The second write of the first recorder replaces its records and leaves the others alone, as in any register subordinate to a recorder.
        await session.WriteAsync(TestSupport.Reserves(first, new StockReserve { Warehouse = warehouse, Nomenclature = nomenclature, Quantity = 7m }), Ct);

        var records = await session.RecordsAsync<StockReserve>(x => x.Warehouse == warehouse, Ct);

        Assert.Equal(2, records.Count);
        Assert.Equal(7m, records.Single(record => record.Recorder == first).Quantity);
        Assert.Equal(5m, records.Single(record => record.Recorder == second).Quantity);
        Assert.All(records, record => Assert.Equal(default, record.Period));
        Assert.Contains("has no periodicity",
            (await Assert.ThrowsAsync<InvalidOperationException>(() => session.SliceLastAsync<StockReserve>(store.Local(2026, 3, 15), cancellationToken: Ct))).Message);

        // An external server keeps the records of the earlier runs: the test takes its own away with it.
        await session.WriteAsync(new RegisterSet<StockReserve> { Recorder = first }, Ct);
        await session.WriteAsync(new RegisterSet<StockReserve> { Recorder = second }, Ct);
    }

    [Fact]
    public async Task A_record_of_the_day_the_zone_skips_midnight_is_written_at_the_start_of_that_day()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        // In Cairo the clocks go forward at midnight on 24 April 2026, and that midnight is on no clock: the day began at 22:00 UTC the day before.
        await using var store = fixture.CreateStore(timeZone: TimeZoneInfo.FindSystemTimeZoneById("Africa/Cairo"));
        await using var session = await store.OpenSessionAsync(Ct);
        var nomenclature = Guid.NewGuid();
        var priceType = Guid.NewGuid();

        await session.WriteAsync(TestSupport.Prices(TestSupport.Price(store.Local(2026, 4, 24, 12, 0, 0), nomenclature, priceType, 100m)), Ct);

        var record = Assert.Single(await session.RecordsAsync<Price>(x => x.Nomenclature == nomenclature, Ct));
        Assert.Equal(new DateTimeOffset(2026, 4, 24, 0, 0, 0, TimeSpan.FromHours(2)), record.Period);
    }
}
