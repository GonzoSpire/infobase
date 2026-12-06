using System.Data;
using Infobase.Registers;
using Infobase.Tests.Samples;

namespace Infobase.Tests;

public sealed class MaterializerTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class Row
    {
        public Guid Id { get; set; }

        public string? Name { get; set; }

        public decimal Amount { get; set; }

        public int? Count { get; set; }

        public string Untouched { get; set; } = "default";
    }

    private sealed class Stranger
    {
        public string Something { get; set; } = string.Empty;
    }

    // A property that is called like the column of a field, and is no field itself.
    [InformationRegister("misleading_rates")]
    private sealed class MisleadingRate : InformationRecord
    {
        [Dimension(ColumnName = "currency")]
        public string Money { get; set; } = string.Empty;

        public string? Currency { get; set; }
    }

    [Fact]
    public async Task A_column_fills_the_property_with_the_matching_name()
    {
        var table = new DataTable();
        table.Columns.Add("id", typeof(Guid));
        table.Columns.Add("name", typeof(string));
        table.Columns.Add("amount", typeof(decimal));
        table.Columns.Add("count", typeof(int));
        table.Columns.Add("extra", typeof(string));
        var id = Guid.NewGuid();
        table.Rows.Add(id, DBNull.Value, 12.5m, 7, "ignored");
        table.Rows.Add(Guid.NewGuid(), "second", -1.25m, DBNull.Value, "ignored");

        var rows = await Materializer.ReadAsync<Row>(table.CreateDataReader(), register: null, Ct);

        Assert.Equal(2, rows.Count);
        Assert.Equal(id, rows[0].Id);
        Assert.Null(rows[0].Name);
        Assert.Equal(12.5m, rows[0].Amount);
        Assert.Equal(7, rows[0].Count);
        Assert.Null(rows[1].Count);
        Assert.Equal("second", rows[1].Name);
        Assert.All(rows, row => Assert.Equal("default", row.Untouched));
    }

    [Fact]
    public async Task A_row_type_without_any_matching_property_is_a_mistake()
    {
        var table = new DataTable();
        table.Columns.Add("id", typeof(Guid));
        table.Rows.Add(Guid.NewGuid());

        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Materializer.ReadAsync<Stranger>(table.CreateDataReader(), register: null, Ct));

        Assert.Contains("has no property that matches a column of the query: id", error.Message);
    }

    [Fact]
    public async Task Into_a_record_a_column_goes_to_the_field_that_stores_it_however_its_property_is_called()
    {
        var table = new DataTable();
        table.Columns.Add("currency_code", typeof(string));
        table.Columns.Add("rate", typeof(decimal));
        table.Columns.Add("extra", typeof(string));
        table.Rows.Add("EUR", 3.4m, "ignored");

        var rows = await Materializer.ReadAsync<Rate>(table.CreateDataReader(), RegisterTypeInspector.Inspect(typeof(Rate)), Ct);

        var record = Assert.Single(rows);
        Assert.Equal("EUR", record.Currency);
        Assert.Equal(3.4m, record.Value);
    }

    [Fact]
    public async Task A_field_wins_from_a_property_that_is_only_called_like_its_column()
    {
        var table = new DataTable();
        table.Columns.Add("currency", typeof(string));
        table.Rows.Add("EUR");

        var rows = await Materializer.ReadAsync<MisleadingRate>(table.CreateDataReader(), RegisterTypeInspector.Inspect(typeof(MisleadingRate)), Ct);

        var record = Assert.Single(rows);
        Assert.Equal("EUR", record.Money);
        Assert.Null(record.Currency);
    }

    [Fact]
    public async Task Without_the_register_nothing_tells_where_a_field_is_stored()
    {
        var table = new DataTable();
        table.Columns.Add("currency_code", typeof(string));
        table.Columns.Add("rate", typeof(decimal));
        table.Rows.Add("EUR", 3.4m);

        // The class has no property called like its columns, so the mistake is told instead of a record left at its defaults.
        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Materializer.ReadAsync<Rate>(table.CreateDataReader(), register: null, Ct));

        Assert.Contains("has no property that matches a column of the query: currency_code, rate", error.Message);
    }

    [Fact]
    public async Task Into_an_element_a_column_goes_to_the_requisite_that_stores_it_however_its_property_is_called()
    {
        var table = new DataTable();
        table.Columns.Add("id", typeof(Guid));
        table.Columns.Add("manager_id", typeof(Guid));
        table.Columns.Add("code", typeof(string));
        var id = Guid.NewGuid();
        var lead = Guid.NewGuid();
        table.Rows.Add(id, lead, "A");
        using var store = new InfobaseStore(options => options
            .WithConnectionString("Host=localhost")
            .Catalog<Partner>());

        var rows = await Materializer.ReadAsync<Partner>(table.CreateDataReader(), store.Model.GetCatalog<Partner>(), Ct);

        var element = Assert.Single(rows);
        Assert.Equal(id, element.Id);
        Assert.Equal(lead, element.Lead);
        Assert.Equal("A", element.Code);
    }

    [Fact]
    public async Task A_column_named_version_fills_the_version_of_an_element()
    {
        var table = new DataTable();
        table.Columns.Add("id", typeof(Guid));
        table.Columns.Add("version", typeof(long));
        var id = Guid.NewGuid();
        table.Rows.Add(id, 42L);
        using var store = new InfobaseStore(options => options
            .WithConnectionString("Host=localhost")
            .Catalog<Partner>());

        var rows = await Materializer.ReadAsync<Partner>(table.CreateDataReader(), store.Model.GetCatalog<Partner>(), Ct);

        // The version is no column of the table: it is the system column of the row, answered under this name.
        Assert.Equal(42L, Assert.Single(rows).Version);
        Assert.Equal(0L, new Partner().Version);
    }

    [Fact]
    public async Task A_column_of_an_enumeration_requisite_is_read_back_as_its_value()
    {
        var table = new DataTable();
        table.Columns.Add("id", typeof(Guid));
        table.Columns.Add("kind", typeof(int));
        table.Columns.Add("delivery", typeof(short));
        table.Rows.Add(Guid.NewGuid(), (int)OfferKind.Work, DBNull.Value);
        table.Rows.Add(Guid.NewGuid(), (int)OfferKind.Service, (short)DeliveryWay.Courier);
        using var store = new InfobaseStore(options => options
            .WithConnectionString("Host=localhost")
            .Catalog<Offer>());

        var rows = await Materializer.ReadAsync<Offer>(table.CreateDataReader(), store.Model.GetCatalog<Offer>(), Ct);

        Assert.Equal(OfferKind.Work, rows[0].Kind);
        Assert.Null(rows[0].Delivery);
        Assert.Equal(OfferKind.Service, rows[1].Kind);
        Assert.Equal(DeliveryWay.Courier, rows[1].Delivery);
    }

    private sealed class DiscountRow
    {
        public Ref<Nomenclature> Nomenclature { get; set; }

        public Ref<Currency>? Currency { get; set; }
    }

    [Fact]
    public async Task A_column_of_a_uuid_is_read_back_into_a_reference_of_a_record_and_of_a_row_class()
    {
        var table = new DataTable();
        table.Columns.Add("nomenclature", typeof(Guid));
        table.Columns.Add("currency", typeof(Guid));
        var nomenclature = Guid.NewGuid();
        var currency = Guid.NewGuid();
        table.Rows.Add(nomenclature, currency);
        table.Rows.Add(Guid.Empty, DBNull.Value);

        var records = await Materializer.ReadAsync<Discount>(table.CreateDataReader(), RegisterTypeInspector.Inspect(typeof(Discount)), Ct);
        var rows = await Materializer.ReadAsync<DiscountRow>(table.CreateDataReader(), register: null, Ct);

        Assert.Equal(new Ref<Nomenclature>(nomenclature), records[0].Nomenclature);
        Assert.Equal(new Ref<Currency>(currency), records[0].Currency);
        Assert.Equal(Ref<Nomenclature>.Empty, records[1].Nomenclature);
        Assert.Null(records[1].Currency);
        Assert.Equal(records.Select(record => record.Nomenclature).ToArray(), rows.Select(row => row.Nomenclature).ToArray());
        Assert.Equal(new Ref<Currency>(currency), rows[0].Currency);
        Assert.Null(rows[1].Currency);
    }

    [Fact]
    public async Task Into_an_element_a_column_of_a_uuid_is_read_back_into_a_reference()
    {
        var table = new DataTable();
        table.Columns.Add("id", typeof(Guid));
        table.Columns.Add("partner", typeof(Guid));
        var id = Guid.NewGuid();
        var partner = Guid.NewGuid();
        table.Rows.Add(id, partner);
        using var store = new InfobaseStore(options => options
            .WithConnectionString("Host=localhost")
            .Catalog<Deal>()
            .Catalog<Partner>()
            .Catalog<Currency>());

        var element = Assert.Single(await Materializer.ReadAsync<Deal>(table.CreateDataReader(), store.Model.GetCatalog<Deal>(), Ct));

        Assert.Equal(id, element.Id);
        Assert.Equal(new Ref<Partner>(partner), element.Partner);
        Assert.Null(element.Currency);
    }
}
