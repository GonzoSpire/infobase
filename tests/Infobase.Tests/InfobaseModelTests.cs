using Infobase.Catalogs;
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

    [Fact]
    public void The_model_knows_its_catalogs_by_element_class_and_an_owned_catalog_knows_its_owner()
    {
        using var store = CreateCatalogStore();

        Assert.Equal(new[] { "nomenclature", "units", "packages", "partners" }, store.Model.Catalogs.Select(catalog => catalog.Name).ToArray());
        Assert.Same(store.Model.GetCatalog(typeof(Partner)), store.Model.GetCatalog<Partner>());
        Assert.Equal("\"cat\".\"partners\"", store.Model.GetCatalog<Partner>().QuotedTableName);
        Assert.Same(store.Model.GetCatalog<Nomenclature>(), store.Model.GetCatalog<Unit>().Owner);
        Assert.Same(store.Model.GetCatalog<Unit>(), store.Model.GetCatalog<Package>().Owner);
    }

    [Fact]
    public void A_class_that_is_not_a_catalog_is_rejected()
    {
        using var store = CreateCatalogStore();

        Assert.Contains("is not a catalog of this store",
            Assert.Throws<InvalidOperationException>(() => store.Model.GetCatalog(typeof(string))).Message);
        Assert.Contains("is not a register of this store",
            Assert.Throws<InvalidOperationException>(() => store.Model.Get(typeof(Partner))).Message);
    }

    [Fact]
    public void A_catalog_name_used_twice_is_rejected()
    {
        var error = Assert.Throws<InvalidOperationException>(() => CreateCatalogStore(options => options.Catalog<Partners>()));

        Assert.Contains("'partners' is used by more than one element class", error.Message);
    }

    [Fact]
    public void An_element_class_registered_twice_is_rejected()
    {
        var error = Assert.Throws<InvalidOperationException>(() => CreateCatalogStore(options => options.Catalog(typeof(Partner))));

        Assert.Contains("is registered more than once", error.Message);
    }

    [Fact]
    public void An_owner_that_is_not_a_catalog_of_the_store_is_rejected()
    {
        var error = Assert.Throws<InvalidOperationException>(() => new InfobaseStore(options => options
            .WithConnectionString("Host=localhost")
            .Catalog<Package>()));

        Assert.Contains("of the catalog 'packages' is not a catalog of this store", error.Message);
    }

    [Fact]
    public void An_owner_that_is_owned_in_a_circle_is_rejected()
    {
        var error = Assert.Throws<InvalidOperationException>(() => new InfobaseStore(options => options
            .WithConnectionString("Host=localhost")
            .Catalog<FirstInCircle>()
            .Catalog<SecondInCircle>()));

        Assert.Contains("is owned by 'second_in_circle' in a circle", error.Message);
    }

    [Fact]
    public void An_owner_of_a_predefined_element_given_by_a_name_is_a_predefined_element_of_the_owner()
    {
        var error = Assert.Throws<InvalidOperationException>(() => new InfobaseStore(options => options
            .WithConnectionString("Host=localhost")
            .Catalog<Country>()
            .Catalog<WheelOfNothing>()));

        Assert.Equal(
            "The predefined element 'Front' of the catalog 'wheels_of_nothing' has the owner 'Truck', "
            + "which is not a predefined element of the catalog 'countries'.",
            error.Message);
    }

    [Fact]
    public void A_catalog_and_a_register_may_share_a_name()
    {
        using var store = new InfobaseStore(options => options
            .WithConnectionString("Host=localhost")
            .Register<Price>()
            .Catalog<NamedPrices>());

        Assert.Equal("\"reg\".\"prices\"", store.Model.Get<Price>().QuotedTableName);
        Assert.Equal("\"cat\".\"prices\"", store.Model.GetCatalog<NamedPrices>().QuotedTableName);
    }

    [Fact]
    public void The_model_knows_the_catalog_every_reference_names()
    {
        using var store = new InfobaseStore(options => options
            .WithConnectionString("Host=localhost")
            .Register<Discount>()
            .Register<PartnerStockMovement>()
            .Catalog<Nomenclature>()
            .Catalog<Currency>()
            .Catalog<Partner>()
            .Catalog<Deal>());

        Assert.Equal(typeof(Nomenclature), store.Model.Get<Discount>().Dimensions[0].Reference);
        Assert.Equal(typeof(Currency), store.Model.Get<Discount>().Requisites[0].Reference);
        Assert.Equal(typeof(Partner), store.Model.Get<PartnerStockMovement>().Dimensions[0].Reference);
        Assert.Equal(typeof(Partner), store.Model.GetCatalog<Deal>().Requisites[0].Reference);
    }

    [Fact]
    public void A_reference_to_a_class_that_is_not_a_catalog_of_the_store_is_rejected()
    {
        var ofDimension = Assert.Throws<InvalidOperationException>(() => new InfobaseStore(options => options
            .WithConnectionString("Host=localhost")
            .Register<Discount>()));

        // The dimension names a catalog the store has, and the requisite one it has not.
        var ofRequisite = Assert.Throws<InvalidOperationException>(() => new InfobaseStore(options => options
            .WithConnectionString("Host=localhost")
            .Register<Discount>()
            .Catalog<Nomenclature>()));
        var ofCatalog = Assert.Throws<InvalidOperationException>(() => new InfobaseStore(options => options
            .WithConnectionString("Host=localhost")
            .Register<Discount>()
            .Catalog<Nomenclature>()
            .Catalog<Currency>()
            .Catalog<Deal>()));

        Assert.Equal(
            $"The reference of the dimension 'Nomenclature' of the register 'discounts' is to '{typeof(Nomenclature).FullName}', "
            + "which is not a catalog of this store. Add it with Catalog<T>() or CatalogFrom().",
            ofDimension.Message);
        Assert.Equal(
            $"The reference of the requisite 'Currency' of the register 'discounts' is to '{typeof(Currency).FullName}', "
            + "which is not a catalog of this store. Add it with Catalog<T>() or CatalogFrom().",
            ofRequisite.Message);
        Assert.Equal(
            $"The reference of the requisite 'Partner' of the catalog 'deals' is to '{typeof(Partner).FullName}', "
            + "which is not a catalog of this store. Add it with Catalog<T>() or CatalogFrom().",
            ofCatalog.Message);
    }

    private static InfobaseStore CreateCatalogStore(Action<InfobaseStoreOptions>? add = null) => new(options =>
    {
        options.WithConnectionString("Host=localhost")
            .Catalog<Nomenclature>()
            .Catalog<Unit>()
            .Catalog<Package>()
            .Catalog<Partner>();
        add?.Invoke(options);
    });

    [Catalog("partners")]
    private sealed class Partners : CatalogElement
    {
    }

    [Catalog("first_in_circle", Owner = typeof(SecondInCircle))]
    private sealed class FirstInCircle : CatalogElement
    {
    }

    [Catalog("second_in_circle", Owner = typeof(FirstInCircle))]
    private sealed class SecondInCircle : CatalogElement
    {
    }

    [Catalog("prices")]
    private sealed class NamedPrices : CatalogElement
    {
    }

    // Its owner is a catalog that declares no predefined element, and none of the name given.
    [Catalog("wheels_of_nothing", Owner = typeof(Country))]
    private sealed class WheelOfNothing : CatalogElement
    {
        [Predefined(Owner = "Truck")]
        public static WheelOfNothing Front => new();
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
