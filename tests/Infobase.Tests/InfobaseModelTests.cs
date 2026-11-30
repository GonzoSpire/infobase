using Npgsql;
using Infobase.Registers;
using Infobase.Tests.Samples;

namespace Infobase.Tests;

public sealed class InfobaseModelTests
{
    private static InfobaseStore CreateStore() => new(options => options
        .WithConnectionString("Host=localhost")
        .Register<Price>()
        .Register<StockMovement>());

    [Fact]
    public void The_model_knows_its_registers_by_record_class()
    {
        using var store = CreateStore();

        Assert.Equal(new[] { "prices", "stock" }, store.Model.Registers.Select(register => register.Name).ToArray());
        Assert.Same(store.Model.Get(typeof(Price)), store.Model.Get<Price>());
        Assert.Equal("\"reg\".\"stock\"", store.Model.Get<StockMovement>().QuotedTableName);
    }

    [Fact]
    public void A_class_that_is_not_a_register_is_rejected()
    {
        using var store = CreateStore();

        Assert.Contains("is not a register of this store",
            Assert.Throws<InvalidOperationException>(() => store.Model.Get(typeof(string))).Message);
    }

    [Fact]
    public void An_operation_of_another_kind_of_register_is_rejected()
    {
        using var store = CreateStore();

        Assert.Contains("is a register of kind Information; the operation needs kind Accumulation",
            Assert.Throws<InvalidOperationException>(() => store.Model.Get(typeof(Price), RegisterKind.Accumulation)).Message);
    }

    [Fact]
    public void A_name_used_twice_is_rejected()
    {
        var error = Assert.Throws<InvalidOperationException>(() => new InfobaseStore(options => options
            .WithConnectionString("Host=localhost")
            .Register<Price>()
            .Register<SameNameAsPrice>()));

        Assert.Contains("'prices' is used by more than one record class", error.Message);
    }

    [Fact]
    public void A_record_class_registered_twice_is_rejected()
    {
        var error = Assert.Throws<InvalidOperationException>(() => new InfobaseStore(options => options
            .WithConnectionString("Host=localhost")
            .Register<Price>()
            .Register(typeof(Price))));

        Assert.Contains("is registered more than once", error.Message);
    }

    [Fact]
    public void The_totals_table_of_a_register_cannot_have_the_name_of_another_register()
    {
        var error = Assert.Throws<InvalidOperationException>(() => new InfobaseStore(options => options
            .WithConnectionString("Host=localhost")
            .Register<MonthlyStockMovement>()
            .Register<NamedAsTheTotalsOfTheOther>()));

        Assert.Contains(
            "The totals table of 'monthly_stock' is named 'monthly_stock_totals', which is the name of the register",
            error.Message);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void The_store_needs_exactly_one_of_a_connection_string_and_a_data_source(bool both)
    {
        Action<InfobaseStoreOptions> configure = both
            ? options => options.WithConnectionString("Host=localhost").WithDataSource(new NpgsqlDataSourceBuilder("Host=localhost").Build())
            : options => options.Register<Price>();

        Assert.Contains("exactly one of a connection string or a data source",
            Assert.Throws<InvalidOperationException>(() => new InfobaseStore(configure)).Message);
    }

    [InformationRegister("prices")]
    private sealed class SameNameAsPrice : InformationRecord
    {
        [Dimension]
        public Guid Id { get; set; }
    }

    [AccumulationRegister("monthly_stock_totals")]
    private sealed class NamedAsTheTotalsOfTheOther : AccumulationRecord
    {
        [Dimension]
        public Guid Id { get; set; }

        [Resource]
        public decimal Value { get; set; }
    }
}
