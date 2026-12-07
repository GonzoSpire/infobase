using Npgsql;
using Infobase.Registers;
using Infobase.Tests.Samples;

namespace Infobase.Tests;

public sealed class RegisterSetTests
{
    private static readonly DateTimeOffset March15HalfPastTen = new(2026, 3, 15, 10, 30, 45, 678, TimeSpan.Zero);

    // Two text dimensions: a key is built from their values, which can hold anything.
    [InformationRegister("labels")]
    private sealed class Label : InformationRecord
    {
        [Dimension]
        public string First { get; set; } = string.Empty;

        [Dimension]
        public string Second { get; set; } = string.Empty;
    }

    private static InfobaseStore CreateStore(TimeZoneInfo? timeZone = null, bool zone = true)
    {
        var store = new InfobaseStore(options =>
        {
            options.WithConnectionString("Host=localhost")
                .Register<Price>()
                .Register<DocumentPrice>()
                .Register<StockReserve>()
                .Register<Setting>()
                .Register<StockMovement>()
                .Register<BatchStockMovement>()
                .Register<Label>();
            if (timeZone is not null)
            {
                options.WithTimeZone(timeZone);
            }
        });

        return zone ? store.WithZone() : store;
    }

    // The session is never connected: a set is prepared and checked before the database is touched.
    private static InfobaseSession OpenSession(InfobaseStore store) => new(new NpgsqlConnection("Host=localhost"), store);

    [Fact]
    public async Task A_set_of_a_recorder_gets_the_recorder_its_line_numbers_and_one_period()
    {
        await using var store = CreateStore();
        await using var session = OpenSession(store);
        var recorder = Guid.NewGuid();
        var set = new RegisterSet<StockMovement> { Recorder = recorder, Period = March15HalfPastTen };
        set.Records.Add(new StockMovement { Movement = MovementType.Income, Quantity = 3m, Period = DateTimeOffset.MinValue });
        set.Records.Add(new StockMovement { Movement = MovementType.Expense, Quantity = 1m });

        session.Prepare(store.Model.Get<StockMovement>(), set);

        Assert.Equal(new[] { 1, 2 }, set.Records.Select(record => record.LineNumber).ToArray());
        Assert.All(set.Records, record =>
        {
            Assert.Equal(recorder, record.Recorder);
            Assert.Equal(RegisterPeriod.Normalize(RegisterPeriodicity.Second, March15HalfPastTen, store.Zone), record.Period);
        });
    }

    [Fact]
    public async Task A_register_subordinate_to_a_recorder_needs_the_recorder()
    {
        await using var store = CreateStore();
        await using var session = OpenSession(store);

        Assert.Contains("set Recorder of the set",
            Assert.Throws<InvalidOperationException>(() => session.Prepare(store.Model.Get<StockMovement>(), new RegisterSet<StockMovement>())).Message);
    }

    [Fact]
    public async Task A_register_with_independent_write_takes_no_recorder()
    {
        await using var store = CreateStore();
        await using var session = OpenSession(store);

        Assert.Contains("has independent write mode",
            Assert.Throws<InvalidOperationException>(() => session.Prepare(store.Model.Get<Price>(), new RegisterSet<Price> { Recorder = Guid.NewGuid() })).Message);
    }

    [Fact]
    public async Task A_write_which_rounds_no_period_is_prepared_while_the_store_has_not_read_the_rules_of_its_zone()
    {
        // The rules of the zone are asked by the rounding alone: the write of a register without
        // periodicity needs none of them, and the store is not charged for the read.
        await using var store = CreateStore(zone: false);
        await using var session = OpenSession(store);
        var recorder = Guid.NewGuid();
        var set = new RegisterSet<StockReserve> { Recorder = recorder };
        set.Records.Add(new StockReserve { Warehouse = Guid.NewGuid(), Nomenclature = Guid.NewGuid(), Quantity = 3m });

        session.Prepare(store.Model.Get<StockReserve>(), set);

        Assert.Equal(recorder, set.Records[0].Recorder);
        Assert.Equal(1, set.Records[0].LineNumber);
    }

    [Fact]
    public async Task A_write_which_rounds_a_period_is_refused_while_the_store_has_not_read_the_rules_of_its_zone()
    {
        await using var store = CreateStore(zone: false);
        await using var session = OpenSession(store);
        var set = new RegisterSet<Price>();
        set.Records.Add(new Price { Period = March15HalfPastTen, Nomenclature = Guid.NewGuid() });

        var error = Assert.Throws<InvalidOperationException>(() => session.Prepare(store.Model.Get<Price>(), set));

        Assert.Contains("has not read the rules of its time zone", error.Message);
    }

    [Fact]
    public async Task The_period_of_a_record_is_rounded_to_the_periodicity_of_its_register()
    {
        await using var store = CreateStore();
        await using var session = OpenSession(store);
        var set = new RegisterSet<Price>();
        set.Records.Add(new Price { Period = March15HalfPastTen, Nomenclature = Guid.NewGuid() });

        session.Prepare(store.Model.Get<Price>(), set);

        Assert.Equal(RegisterPeriod.Normalize(RegisterPeriodicity.Day, March15HalfPastTen, store.Zone), set.Records[0].Period);
        Assert.Null(set.Records[0].Recorder);
    }

    [Fact]
    public async Task A_record_without_a_period_cannot_be_written_to_a_periodic_register()
    {
        await using var store = CreateStore();
        await using var session = OpenSession(store);
        var set = new RegisterSet<Price>();
        set.Records.Add(new Price { Period = March15HalfPastTen, Nomenclature = Guid.NewGuid() });
        set.Records.Add(new Price { Nomenclature = Guid.NewGuid() });

        var error = Assert.Throws<InvalidOperationException>(() => session.Prepare(store.Model.Get<Price>(), set));

        Assert.Contains("is periodic, and record 2 of the set has no period: set Period of the record", error.Message);
    }

    [Fact]
    public async Task A_record_without_a_period_cannot_be_written_to_a_register_subordinate_to_a_recorder()
    {
        await using var store = CreateStore();
        await using var session = OpenSession(store);
        var set = new RegisterSet<DocumentPrice> { Recorder = Guid.NewGuid() };
        set.Records.Add(new DocumentPrice { Nomenclature = Guid.NewGuid() });

        var error = Assert.Throws<InvalidOperationException>(() => session.Prepare(store.Model.Get<DocumentPrice>(), set));

        Assert.Contains("is periodic, and record 1 of the set has no period: set Period of the record", error.Message);
    }

    [Fact]
    public async Task A_record_without_a_period_can_be_written_to_a_register_without_periodicity()
    {
        await using var store = CreateStore();
        await using var session = OpenSession(store);
        var set = new RegisterSet<Setting>();
        set.Records.Add(new Setting { Key = "currency", Value = "BYN" });

        session.Prepare(store.Model.Get<Setting>(), set);

        Assert.Equal(default, set.Records[0].Period);
    }

    [Fact]
    public async Task A_set_of_a_register_subordinate_to_a_recorder_and_without_periodicity_gets_the_recorder_and_its_line_numbers()
    {
        await using var store = CreateStore();
        await using var session = OpenSession(store);
        var recorder = Guid.NewGuid();
        var set = new RegisterSet<StockReserve> { Recorder = recorder };
        set.Records.Add(new StockReserve { Warehouse = Guid.NewGuid(), Quantity = 3m });
        set.Records.Add(new StockReserve { Warehouse = Guid.NewGuid(), Quantity = 1m });

        session.Prepare(store.Model.Get<StockReserve>(), set);

        Assert.Equal(new[] { 1, 2 }, set.Records.Select(record => record.LineNumber).ToArray());
        Assert.All(set.Records, record => Assert.Equal(recorder, record.Recorder));
        Assert.All(set.Records, record => Assert.Equal(default, record.Period));
    }

    [Fact]
    public async Task A_set_of_a_register_subordinate_to_a_recorder_is_refused_without_its_recorder()
    {
        await using var store = CreateStore();
        await using var session = OpenSession(store);
        var set = new RegisterSet<StockReserve>();
        set.Records.Add(new StockReserve { Quantity = 3m });

        var error = Assert.Throws<InvalidOperationException>(() => session.Prepare(store.Model.Get<StockReserve>(), set));

        Assert.Contains("is subordinate to a recorder: set Recorder of the set", error.Message);
    }

    // Both sides of Greenwich, from UTC-12 to UTC+14, by whole hours and by a quarter of an hour:
    // a period left out was the error of the clock in a zone east of UTC, and the first day of year 1 in the others.
    [Theory]
    [InlineData("Etc/GMT+12")]
    [InlineData("America/Adak")]
    [InlineData("America/New_York")]
    [InlineData("UTC")]
    [InlineData("Europe/Berlin")]
    [InlineData("Europe/Moscow")]
    [InlineData("Asia/Kathmandu")]
    [InlineData("Pacific/Kiritimati")]
    public async Task A_set_without_a_period_is_refused_in_every_time_zone(string zoneId)
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById(zoneId);
        await using var store = CreateStore(zone);
        await using var session = OpenSession(store);
        var prices = new RegisterSet<Price>();
        prices.Records.Add(new Price { Nomenclature = Guid.NewGuid() });
        var documentPrices = new RegisterSet<DocumentPrice> { Recorder = Guid.NewGuid() };
        documentPrices.Records.Add(new DocumentPrice { Nomenclature = Guid.NewGuid() });
        var stock = new RegisterSet<StockMovement> { Recorder = Guid.NewGuid() };
        stock.Records.Add(new StockMovement { Movement = MovementType.Income });

        var ofARecord = Assert.Throws<InvalidOperationException>(() => session.Prepare(store.Model.Get<Price>(), prices));
        var ofARecordOfARecorder = Assert.Throws<InvalidOperationException>(() => session.Prepare(store.Model.Get<DocumentPrice>(), documentPrices));
        var ofASet = Assert.Throws<InvalidOperationException>(() => session.Prepare(store.Model.Get<StockMovement>(), stock));

        Assert.Contains("record 1 of the set has no period: set Period of the record", ofARecord.Message);
        Assert.Contains("record 1 of the set has no period: set Period of the record", ofARecordOfARecorder.Message);
        Assert.Contains("set Period of the set", ofASet.Message);
    }

    [Fact]
    public async Task A_set_of_an_accumulation_register_with_records_needs_a_period()
    {
        await using var store = CreateStore();
        await using var session = OpenSession(store);
        var set = new RegisterSet<StockMovement> { Recorder = Guid.NewGuid() };
        set.Records.Add(new StockMovement { Movement = MovementType.Income, Warehouse = Guid.NewGuid(), Nomenclature = Guid.NewGuid() });

        var error = Assert.Throws<InvalidOperationException>(() => session.Prepare(store.Model.Get<StockMovement>(), set));

        Assert.Contains("takes one period for all its records from the set: set Period of the set", error.Message);
    }

    [Fact]
    public async Task An_empty_set_of_an_accumulation_register_needs_no_period()
    {
        await using var store = CreateStore();
        await using var session = OpenSession(store);

        // An empty set writes no record: it only clears the recorder.
        session.Prepare(store.Model.Get<StockMovement>(), new RegisterSet<StockMovement> { Recorder = Guid.NewGuid() });
    }

    [Fact]
    public async Task A_period_on_the_set_of_a_register_with_independent_write_cannot_be_written()
    {
        await using var store = CreateStore();
        await using var session = OpenSession(store);
        var set = new RegisterSet<Price> { Period = March15HalfPastTen };
        set.Records.Add(new Price { Period = March15HalfPastTen, Nomenclature = Guid.NewGuid() });

        var error = Assert.Throws<InvalidOperationException>(() => session.Prepare(store.Model.Get<Price>(), set));

        Assert.Contains("is an information register: every record has its own period, and the Period of the set is not looked at", error.Message);
    }

    [Fact]
    public async Task A_period_on_the_set_of_a_register_subordinate_to_a_recorder_cannot_be_written()
    {
        await using var store = CreateStore();
        await using var session = OpenSession(store);
        var set = new RegisterSet<DocumentPrice> { Recorder = Guid.NewGuid(), Period = March15HalfPastTen };
        set.Records.Add(new DocumentPrice { Period = March15HalfPastTen, Nomenclature = Guid.NewGuid() });

        var error = Assert.Throws<InvalidOperationException>(() => session.Prepare(store.Model.Get<DocumentPrice>(), set));

        Assert.Contains("is an information register: every record has its own period, and the Period of the set is not looked at", error.Message);
    }

    [Fact]
    public async Task A_period_on_the_set_of_a_register_without_periodicity_cannot_be_written()
    {
        await using var store = CreateStore();
        await using var session = OpenSession(store);
        var set = new RegisterSet<Setting> { Period = March15HalfPastTen };
        set.Records.Add(new Setting { Key = "currency", Value = "BYN" });

        var error = Assert.Throws<InvalidOperationException>(() => session.Prepare(store.Model.Get<Setting>(), set));

        Assert.Contains("is an information register: every record has its own period, and the Period of the set is not looked at", error.Message);
    }

    [Fact]
    public async Task Two_records_with_one_key_cannot_be_in_one_set()
    {
        await using var store = CreateStore();
        await using var session = OpenSession(store);
        var nomenclature = Guid.NewGuid();
        var set = new RegisterSet<Price>();
        set.Records.Add(new Price { Period = March15HalfPastTen, Nomenclature = nomenclature, Value = 1m });
        // The same day at another time: the same key after rounding.
        set.Records.Add(new Price { Period = March15HalfPastTen.AddHours(6), Nomenclature = nomenclature, Value = 2m });

        Assert.Contains("more than one record with the period",
            Assert.Throws<InvalidOperationException>(() => session.Prepare(store.Model.Get<Price>(), set)).Message);
    }

    [Fact]
    public async Task Two_records_with_one_key_cannot_be_in_one_set_of_a_register_without_periodicity()
    {
        await using var store = CreateStore();
        await using var session = OpenSession(store);
        var set = new RegisterSet<Setting>();
        set.Records.Add(new Setting { Key = "currency", Value = "BYN", Period = March15HalfPastTen });
        // The table has no period column, so another period does not make another key.
        set.Records.Add(new Setting { Key = "currency", Value = "USD", Period = March15HalfPastTen.AddDays(1) });

        Assert.Contains("more than one record with the same dimensions",
            Assert.Throws<InvalidOperationException>(() => session.Prepare(store.Model.Get<Setting>(), set)).Message);
    }

    [Fact]
    public async Task A_register_without_periodicity_keeps_the_period_of_its_records_untouched()
    {
        await using var store = CreateStore();
        await using var session = OpenSession(store);
        var set = new RegisterSet<Setting>();
        set.Records.Add(new Setting { Key = "currency", Value = "BYN", Period = March15HalfPastTen });

        session.Prepare(store.Model.Get<Setting>(), set);

        Assert.Equal(March15HalfPastTen, set.Records[0].Period);
    }

    [Fact]
    public async Task A_record_with_a_null_dimension_cannot_be_written_to_a_register_that_keeps_totals()
    {
        await using var store = CreateStore();
        await using var session = OpenSession(store);
        var set = new RegisterSet<BatchStockMovement> { Recorder = Guid.NewGuid(), Period = March15HalfPastTen };
        set.Records.Add(new BatchStockMovement { Store = "central", Movement = MovementType.Income, Quantity = 3m });
        set.Records.Add(new BatchStockMovement { Store = null!, Movement = MovementType.Income, Quantity = 1m });

        var error = Assert.Throws<InvalidOperationException>(() => session.Prepare(store.Model.Get<BatchStockMovement>(), set));

        Assert.Contains("keeps totals, and a dimension of its records cannot be null: 'Store' of record 2 is", error.Message);
    }

    [Fact]
    public async Task A_record_with_a_null_dimension_cannot_be_written_to_a_register_with_independent_write()
    {
        await using var store = CreateStore();
        await using var session = OpenSession(store);
        var set = new RegisterSet<Setting>();
        set.Records.Add(new Setting { Key = "currency", Value = "BYN" });
        set.Records.Add(new Setting { Key = null!, Value = "USD" });

        var error = Assert.Throws<InvalidOperationException>(() => session.Prepare(store.Model.Get<Setting>(), set));

        Assert.Contains("has independent write mode, and a dimension of its records cannot be null: 'Key' of record 2 is", error.Message);
    }

    [Fact]
    public async Task Two_records_whose_keys_read_alike_are_not_doubles()
    {
        await using var store = CreateStore();
        await using var session = OpenSession(store);
        var separator = "\u001f";
        var set = new RegisterSet<Label>();
        // The key of a record is joined with the separator. Read as three parts, both of these keys are x, y, z:
        // only the length of every part tells them apart.
        set.Records.Add(new Label { First = "x" + separator + "String:y", Second = "z" });
        set.Records.Add(new Label { First = "x", Second = "y" + separator + "String:z" });

        session.Prepare(store.Model.Get<Label>(), set);

        Assert.Equal(2, set.Records.Count);
    }
}

public sealed class RegisterMomentTests
{
    [Fact]
    public void A_date_without_time_is_a_boundary_as_in_1C()
    {
        RegisterMoment moment = new DateTimeOffset(2026, 3, 15, 0, 0, 0, TimeSpan.FromHours(3));

        Assert.True(moment.IsBoundary);
    }

    [Fact]
    public void A_date_with_time_is_a_moment()
    {
        RegisterMoment moment = new DateTimeOffset(2026, 3, 15, 0, 0, 1, TimeSpan.FromHours(3));

        Assert.False(moment.IsBoundary);
        Assert.True(RegisterMoment.At(moment.Value) == moment);
    }
}
