using System.Linq.Expressions;
using Infobase.Registers;
using Infobase.Tests.Samples;

namespace Infobase.Tests;

public sealed class FilterTranslatorTests
{
    private static readonly DateTimeOffset NoonMarch15 = new(2026, 3, 15, 12, 0, 0, TimeSpan.Zero);

    private static readonly DateTimeOffset January1 = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private static readonly DateTimeOffset April1 = new(2026, 4, 1, 0, 0, 0, TimeSpan.Zero);

    private static InfobaseStore CreateStore() => new(options => options
        .WithConnectionString("Host=localhost")
        .Register<Price>()
        .Register<Setting>()
        .Register<StockMovement>()
        .Register<MonthlyStockMovement>()
        .Register<Sale>());

    [Fact]
    public void A_comparison_of_a_field_with_a_value_is_a_quoted_column_and_a_parameter()
    {
        using var store = CreateStore();
        var nomenclature = Guid.NewGuid();

        var statement = store.Sql.SliceLast<Price>(NoonMarch15, x => x.Nomenclature == nomenclature && x.Value > 10m);

        Assert.Equal("""AND (("nomenclature" = @p1) AND ("value" > @p2))""", Condition(statement.Text));
        Assert.Equal(new object?[] { nomenclature, 10m }, statement.Parameters.Skip(1).Select(parameter => parameter.Value).ToArray());
    }

    [Fact]
    public void A_value_can_stand_on_the_left()
    {
        using var store = CreateStore();

        Assert.Equal("""AND (@p1 <= "value")""", Condition(store.Sql.SliceLast<Price>(NoonMarch15, x => 10m <= x.Value).Text));
    }

    [Fact]
    public void Not_and_Or_keep_their_priority()
    {
        using var store = CreateStore();

        Assert.Equal("""AND (NOT (("value" > @p1)) OR ("note" IS NULL))""", Condition(store.Sql.SliceLast<Price>(NoonMarch15, x => !(x.Value > 10m) || x.Note == null).Text));
    }

    [Fact]
    public void Arithmetic_on_a_resource_goes_to_SQL()
    {
        using var store = CreateStore();

        Assert.Equal("""AND ((("value" + @p1) * @p2) >= @p3)""", Condition(store.Sql.SliceLast<Price>(NoonMarch15, x => (x.Value + 1m) * 2m >= 10m).Text));
    }

    [Fact]
    public void A_comparison_with_null_tests_for_null()
    {
        using var store = CreateStore();
        string? note = null;

        Assert.Equal("""AND ("note" IS NULL)""", Condition(store.Sql.SliceLast<Price>(NoonMarch15, x => x.Note == null).Text));
        Assert.Equal("""AND ("note" IS NOT NULL)""", Condition(store.Sql.SliceLast<Price>(NoonMarch15, x => null != x.Note).Text));
        Assert.Equal("""AND ("note" IS NULL)""", Condition(store.Sql.SliceLast<Price>(NoonMarch15, x => x.Note == note).Text));
    }

    [Fact]
    public void A_nullable_requisite_compares_with_a_value_and_with_null()
    {
        using var store = CreateStore();
        var order = Guid.NewGuid();

        Assert.Equal("""AND ("order" = @p3)""", Condition(store.Sql.Turnovers<Sale, SaleTurnoverRow>(January1, April1, condition: x => x.Order == order).Text));
        Assert.Equal("""AND ("order" IS NOT NULL)""", Condition(store.Sql.Turnovers<Sale, SaleTurnoverRow>(January1, April1, condition: x => x.Order != null).Text));
    }

    [Fact]
    public void Contains_of_a_list_or_an_array_becomes_IN()
    {
        using var store = CreateStore();
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        List<Guid> ids = [first, second];

        Assert.Equal("""AND ("nomenclature" IN (@p1, @p2))""", Condition(store.Sql.SliceLast<Price>(NoonMarch15, x => ids.Contains(x.Nomenclature)).Text));
        Assert.Equal("""AND ("nomenclature" IN (@p1, @p2))""", Condition(store.Sql.SliceLast<Price>(NoonMarch15, x => new[] { first, second }.Contains(x.Nomenclature)).Text));
    }

    [Fact]
    public void Contains_of_an_empty_list_matches_nothing()
    {
        using var store = CreateStore();
        var ids = new List<Guid>();

        var statement = store.Sql.SliceLast<Price>(NoonMarch15, x => ids.Contains(x.Nomenclature));

        Assert.Equal("""AND ("nomenclature" IN (@p1))""", Condition(statement.Text));
        Assert.True(statement.Parameters[1].Value is DBNull);
    }

    [Fact]
    public void String_methods_become_LIKE_with_the_wildcards_escaped()
    {
        using var store = CreateStore();

        var contains = store.Sql.SliceLast<Price>(NoonMarch15, x => x.Note!.Contains("50%_off"));
        var starts = store.Sql.SliceLast<Price>(NoonMarch15, x => x.Note!.StartsWith("ab"));
        var ends = store.Sql.SliceLast<Price>(NoonMarch15, x => x.Note!.EndsWith("cd"));

        Assert.Equal("""AND ("note" LIKE @p1 ESCAPE '\')""", Condition(contains.Text));
        Assert.Equal(@"%50\%\_off%", contains.Parameters[1].Value);
        Assert.Equal(@"ab%", starts.Parameters[1].Value);
        Assert.Equal(@"%cd", ends.Parameters[1].Value);
    }

    [Fact]
    public void Equals_compares_like_the_equality_operator()
    {
        using var store = CreateStore();
        var nomenclature = Guid.NewGuid();

        Assert.Equal("""AND ("nomenclature" = @p1)""", Condition(store.Sql.SliceLast<Price>(NoonMarch15, x => x.Nomenclature.Equals(nomenclature)).Text));
        Assert.Equal("""AND ("nomenclature" = @p1)""", Condition(store.Sql.SliceLast<Price>(NoonMarch15, x => Equals(x.Nomenclature, nomenclature)).Text));
    }

    [Fact]
    public void The_standard_fields_of_a_record_are_conditions_too()
    {
        using var store = CreateStore();
        var recorder = Guid.NewGuid();

        Assert.Equal("""AND ("period" >= @p1)""", Condition(store.Sql.SliceLast<Price>(NoonMarch15, x => x.Period >= January1).Text));
        Assert.Equal("""AND (("recorder" = @p3) AND ("line_number" > @p4))""", Condition(store.Sql.Turnovers<StockMovement, StockTurnoverRow>(January1, April1, condition: x => x.Recorder == recorder && x.LineNumber > 2).Text));

        var movement = store.Sql.Turnovers<StockMovement, StockTurnoverRow>(January1, April1, condition: x => x.Movement == MovementType.Income);
        Assert.Equal("""AND ("movement" = @p3)""", Condition(movement.Text));
        // The compiler compares the enumeration as an int: Convert(x.Movement, Int32) == 1.
        Assert.Equal(1, movement.Parameters[3].Value);
    }

    [Fact]
    public void A_standard_field_that_the_register_does_not_store_is_rejected()
    {
        using var store = CreateStore();

        Assert.Throws<NotSupportedException>(() => store.Sql.SliceLast<Price>(NoonMarch15, x => x.Recorder == Guid.Empty));
        Assert.Throws<NotSupportedException>(() => store.Sql.SliceLast<Price>(NoonMarch15, x => x.LineNumber > 1));
        Assert.Throws<NotSupportedException>(() => store.Sql.DeleteByCondition(store.Model.Get<Setting>(), (Expression<Func<Setting, bool>>)(x => x.Period >= January1)));
        Assert.Throws<NotSupportedException>(() => store.Sql.Turnovers<Sale, SaleTurnoverRow>(January1, April1, condition: x => x.Movement == MovementType.Income));
    }

    [Fact]
    public void What_the_translator_does_not_know_is_rejected_and_not_guessed()
    {
        using var store = CreateStore();

        Assert.Throws<NotSupportedException>(() => store.Sql.SliceLast<Price>(NoonMarch15, x => x.Note!.Length > 2));
        Assert.Throws<NotSupportedException>(() => store.Sql.SliceLast<Price>(NoonMarch15, x => (x.Value > 1m ? 1 : 2) == 1));
        Assert.Throws<NotSupportedException>(() => store.Sql.SliceLast<Price>(NoonMarch15, x => x.Value.ToString() == "1"));
        Assert.Throws<NotSupportedException>(() => store.Sql.SliceLast<Price>(NoonMarch15, x => Math.Round(x.Value) > 1m));
    }

    [Fact]
    public void Only_a_condition_over_the_dimensions_alone_selects_whole_combinations()
    {
        using var store = CreateStore();
        var register = store.Model.Get<MonthlyStockMovement>();
        Guid[] warehouses = [Guid.NewGuid()];
        Expression<Func<MonthlyStockMovement, bool>> oneDimension = x => x.Warehouse == warehouses[0];
        Expression<Func<MonthlyStockMovement, bool>> manyDimensions = x => warehouses.Contains(x.Warehouse) && x.Nomenclature != Guid.Empty;
        Expression<Func<MonthlyStockMovement, bool>> movement = x => x.Movement == MovementType.Income;
        Expression<Func<MonthlyStockMovement, bool>> recorder = x => x.Recorder == Guid.Empty;
        Expression<Func<MonthlyStockMovement, bool>> period = x => x.Period >= NoonMarch15;
        Expression<Func<MonthlyStockMovement, bool>> resource = x => x.Quantity > 0m;

        Assert.True(FilterTranslator.IsOverDimensions(register, oneDimension));
        Assert.True(FilterTranslator.IsOverDimensions(register, manyDimensions));
        Assert.False(FilterTranslator.IsOverDimensions(register, movement));
        Assert.False(FilterTranslator.IsOverDimensions(register, recorder));
        Assert.False(FilterTranslator.IsOverDimensions(register, period));
        Assert.False(FilterTranslator.IsOverDimensions(register, resource));
    }

    [Fact]
    public void A_grouping_names_dimensions_in_the_order_given()
    {
        using var store = CreateStore();

        // One dimension; an object of dimensions, in its order; an object without a member: the totals of the whole register.
        Assert.Equal("SELECT \"warehouse\", @p0 AS \"period\", \"quantity\", \"amount\"", Head(store.Sql.Balance<StockMovement>(NoonMarch15, grouping: x => x.Warehouse).Text));
        Assert.Equal("SELECT \"nomenclature\", \"warehouse\", @p0 AS \"period\", \"quantity\", \"amount\"", Head(store.Sql.Balance<StockMovement>(NoonMarch15, grouping: x => new { x.Nomenclature, x.Warehouse }).Text));
        Assert.Equal("SELECT \"nomenclature\", \"warehouse\", @p0 AS \"period\", \"quantity\", \"amount\"", Head(store.Sql.Balance<StockMovement>(NoonMarch15, grouping: x => new { Nomenclature = x.Nomenclature, Warehouse = x.Warehouse }).Text));
        Assert.Equal("SELECT @p0 AS \"period\", \"quantity\", \"amount\"", Head(store.Sql.Balance<StockMovement>(NoonMarch15, grouping: x => new { }).Text));
    }

    [Fact]
    public void A_grouping_names_dimensions_alone()
    {
        using var store = CreateStore();
        var warehouse = Guid.NewGuid();

        Assert.Equal(
            "'Quantity' is not a dimension of the register 'stock': a virtual table is grouped by dimensions alone.",
            Assert.Throws<NotSupportedException>(() => store.Sql.Balance<StockMovement>(NoonMarch15, grouping: x => x.Quantity)).Message);
        Assert.Contains("'Period' is not a dimension of the register 'stock'",
            Assert.Throws<NotSupportedException>(() => store.Sql.Balance<StockMovement>(NoonMarch15, grouping: x => x.Period)).Message);
        Assert.Equal(
            "The dimension 'Warehouse' of the register 'stock' is named twice in its grouping.",
            Assert.Throws<NotSupportedException>(() => store.Sql.Balance<StockMovement>(NoonMarch15, grouping: x => new { First = x.Warehouse, Second = x.Warehouse })).Message);
        Assert.Contains("Only a dimension of the record, or an object of dimensions, can group the rows of a virtual table",
            Assert.Throws<NotSupportedException>(() => store.Sql.Balance<StockMovement>(NoonMarch15, grouping: x => x.Warehouse == warehouse)).Message);
        Assert.Throws<NotSupportedException>(() => store.Sql.Balance<StockMovement>(NoonMarch15, grouping: x => new { x.Warehouse, Sum = x.Quantity + 1m }));
        Assert.Throws<NotSupportedException>(() => store.Sql.Balance<StockMovement>(NoonMarch15, grouping: x => x.Warehouse.ToString()));
    }

    [Fact]
    public void A_condition_over_an_element_names_its_standard_attributes_and_its_requisites()
    {
        using var store = CreateCatalogStore();
        var lead = Guid.NewGuid();

        Assert.Equal("""(("parent" IS NULL) AND ("due" IS NULL))""", Where(store.Sql.Select<Job>(x => x.Parent == null && x.Due == null).Text));
        Assert.Equal("""(("code" = @p0) AND ("manager_id" = @p1))""", Where(store.Sql.Select<Partner>(x => x.Code == "A" && x.Lead == lead).Text));
        Assert.Equal("""("description" LIKE @p0 ESCAPE '\')""", Where(store.Sql.Select<Country>(x => x.Description!.Contains("Bel")).Text));
    }

    [Fact]
    public void An_enumeration_requisite_is_compared_with_a_member_as_its_integer()
    {
        using var store = CreateCatalogStore();
        var work = OfferKind.Work;

        var statement = store.Sql.Select<Offer>(x => x.Kind == OfferKind.Service && x.Kind != work && x.Delivery == null);

        Assert.Equal("""((("kind" = @p0) AND ("kind" <> @p1)) AND ("delivery" IS NULL))""", Where(statement.Text));
        Assert.Equal(new object?[] { 2, 1 }, statement.Parameters.Select(parameter => parameter.Value).ToArray());
    }

    [Fact]
    public void A_list_of_ids_and_a_negated_standard_attribute_select_the_unmarked_elements()
    {
        using var store = CreateCatalogStore();
        var ids = new[] { Guid.NewGuid(), Guid.NewGuid() };

        Assert.Equal(
            """(("id" IN (@p0, @p1)) AND NOT ("deletion_mark"))""",
            Where(store.Sql.Select<Country>(x => ids.Contains(x.Id) && !x.DeletionMark).Text));
    }

    [Fact]
    public void The_name_of_a_predefined_element_is_a_field_of_a_condition_in_a_catalog_that_declares_some()
    {
        using var store = CreateCatalogStore();

        Assert.Equal("""("predefined" = @p0)""", Where(store.Sql.Select<Currency>(x => x.Predefined == "Usd").Text));
        Assert.Equal(
            """(("predefined" IS NOT NULL) AND ("code" = @p0))""",
            Where(store.Sql.Select<Currency>(x => x.Predefined != null && x.Code == "USD").Text));
    }

    [Fact]
    public void The_name_of_a_predefined_element_is_no_field_of_a_condition_in_a_catalog_that_declares_none()
    {
        using var store = CreateCatalogStore();

        Assert.Equal(
            "'Predefined' is not a stored field of the catalog 'countries' and cannot be used in its condition.",
            Assert.Throws<NotSupportedException>(() => store.Sql.Select<Country>(x => x.Predefined == null)).Message);
    }

    [Fact]
    public void A_standard_attribute_the_catalog_does_not_store_is_no_field_of_its_condition()
    {
        using var store = CreateCatalogStore();

        Assert.Equal(
            "'Code' is not a stored field of the catalog 'countries' and cannot be used in its condition.",
            Assert.Throws<NotSupportedException>(() => store.Sql.Select<Country>(x => x.Code == "A")).Message);
        Assert.Contains("'Owner' is not a stored field of the catalog 'jobs'",
            Assert.Throws<NotSupportedException>(() => store.Sql.Select<Job>(x => x.Owner == Guid.NewGuid())).Message);
    }

    [Fact]
    public void A_key_of_an_order_is_the_column_of_its_field_and_nothing_else()
    {
        using var store = CreateCatalogStore();
        var partners = store.Model.GetCatalog<Partner>();
        var offers = store.Model.GetCatalog<Offer>();
        Expression<Func<Partner, object?>> code = x => x.Code;
        Expression<Func<Offer, object?>> kind = x => x.Kind;
        Expression<Func<Offer, object?>> delivery = x => x.Delivery;
        Expression<Func<Partner, object?>> version = x => x.Version;
        Expression<Func<Partner, object?>> length = x => x.Code!.Length;

        // A field of a value type is typed as an object in its key: the conversion is not a column.
        Assert.Equal("\"code\"", FilterTranslator.OrderColumn(partners, code));
        Assert.Equal("\"kind\"", FilterTranslator.OrderColumn(offers, kind));
        Assert.Equal("\"delivery\"", FilterTranslator.OrderColumn(offers, delivery));
        Assert.Equal(
            "'Version' is not a stored field of the catalog 'partners' and cannot be used in its order.",
            Assert.Throws<NotSupportedException>(() => FilterTranslator.OrderColumn(partners, version)).Message);
        Assert.Equal(
            "Only a stored field of the element itself can order the elements of a catalog, like x => x.Code: x.Code.Length.",
            Assert.Throws<NotSupportedException>(() => FilterTranslator.OrderColumn(partners, length)).Message);
    }

    [Fact]
    public void The_version_of_an_element_is_no_field_of_its_condition()
    {
        using var store = CreateCatalogStore();

        Assert.Equal(
            "'Version' is not a stored field of the catalog 'countries' and cannot be used in its condition.",
            Assert.Throws<NotSupportedException>(() => store.Sql.Select<Country>(x => x.Version == 1L)).Message);
    }

    [Fact]
    public void The_prefix_of_the_code_is_no_field_of_a_condition()
    {
        using var store = CreateCatalogStore();

        Assert.Equal(
            "'CodePrefix' is not a stored field of the catalog 'warehouses' and cannot be used in its condition.",
            Assert.Throws<NotSupportedException>(() => store.Sql.Select<Warehouse>(x => x.CodePrefix == "AB")).Message);
    }

    [Fact]
    public void The_readers_of_a_parent_of_an_owner_and_of_a_hierarchy_take_a_condition_as_the_select_does()
    {
        using var store = CreateCatalogStore();
        var ids = new[] { Guid.NewGuid(), Guid.NewGuid() };

        Assert.Equal(
            """("due" IS NULL)""",
            Appended(store.Sql.SelectByParent<Job>(ids[0], x => x.Due == null).Text));
        Assert.Equal(
            """(("id" IN (@p1, @p2)) AND NOT ("deletion_mark"))""",
            Appended(store.Sql.SelectByParent<Job>(ids[0], x => ids.Contains(x.Id) && !x.DeletionMark).Text));
        Assert.Equal(
            """WHERE NOT "visited" AND (("id" IN (@p1, @p2)) AND NOT ("deletion_mark"))""",
            store.Sql.SelectInHierarchy<Job>(ids[0], x => ids.Contains(x.Id) && !x.DeletionMark).Text
                .Split('\n').Single(line => line.StartsWith("WHERE NOT", StringComparison.Ordinal)));

        using var owned = new InfobaseStore(options => options
            .WithConnectionString("Host=localhost")
            .Catalog<Nomenclature>()
            .Catalog<Unit>());

        Assert.Equal(
            """(("code" = @p1) AND ("factor" > @p2))""",
            Appended(owned.Sql.SelectByOwner<Unit>(ids[0], x => x.Code == "1" && x.Factor > 1m).Text));
    }

    // The condition a reader selects by a parent or an owner appends: what stands after the AND of its WHERE.
    private static string Appended(string text)
    {
        var start = text.IndexOf(" AND ", StringComparison.Ordinal) + " AND ".Length;
        Assert.True(start > " AND ".Length, text);
        return text[start..text.IndexOf('\n', start)];
    }

    [Fact]
    public void The_messages_of_a_condition_speak_of_the_element_and_the_catalog()
    {
        using var store = CreateCatalogStore();

        Assert.Contains("The method 'ToString' is not supported in a condition of a catalog",
            Assert.Throws<NotSupportedException>(() => store.Sql.Select<Country>(x => x.ToString() == "a")).Message);
        Assert.Equal("The element itself is not a condition: compare its fields, like x => x.Description == name.",
            Assert.Throws<NotSupportedException>(() => store.Sql.Select<Country>(x => x == null)).Message);
        Assert.Contains("An object constructor is not supported in a condition of a catalog",
            Assert.Throws<NotSupportedException>(() => store.Sql.Select<Country>(x => new { x.Id } == null)).Message);
    }

    [Fact]
    public void The_messages_of_a_condition_of_a_register_still_speak_of_the_record()
    {
        using var store = CreateStore();

        Assert.Contains("The method 'ToString' is not supported in a condition of a register",
            Assert.Throws<NotSupportedException>(() => store.Sql.Records<Price>(x => x.ToString() == "a")).Message);
        Assert.Equal("The record itself is not a condition: compare its fields, like x => x.Warehouse == id.",
            Assert.Throws<NotSupportedException>(() => store.Sql.Records<Setting>(x => x == null)).Message);
    }

    // The condition part of a statement of a catalog: from WHERE to the end of its line.
    private static string Where(string text)
    {
        var start = text.IndexOf("WHERE ", StringComparison.Ordinal) + "WHERE ".Length;
        Assert.True(start >= "WHERE ".Length, text);
        return text[start..text.IndexOf('\n', start)];
    }

    private static InfobaseStore CreateCatalogStore() => new(options => options
        .WithConnectionString("Host=localhost")
        .Catalog<Job>()
        .Catalog<Country>()
        .Catalog<Partner>()
        .Catalog<Offer>()
        .Catalog<Warehouse>()
        .Catalog<Currency>());

    private static InfobaseStore CreateReferenceStore() => new(options => options
        .WithConnectionString("Host=localhost")
        .Register<Discount>()
        .Catalog<Nomenclature>()
        .Catalog<Currency>());

    [Fact]
    public void A_reference_compares_with_an_id_with_a_reference_and_with_an_element()
    {
        using var store = CreateReferenceStore();
        var id = Guid.NewGuid();
        Ref<Nomenclature> reference = id;
        var element = new Nomenclature { Id = id };

        var byId = store.Sql.SliceLast<Discount>(NoonMarch15, x => x.Nomenclature == id);
        var byReference = store.Sql.SliceLast<Discount>(NoonMarch15, x => x.Nomenclature == reference);
        var byElement = store.Sql.SliceLast<Discount>(NoonMarch15, x => x.Nomenclature == element);

        Assert.Equal("""AND ("nomenclature" = @p1)""", Condition(byId.Text));
        Assert.Equal(new object?[] { id }, byId.Parameters.Skip(1).Select(parameter => parameter.Value).ToArray());
        Assert.Equal(byId.Text, byReference.Text);
        Assert.Equal(byId.Text, byElement.Text);
        Assert.Equal(new object?[] { id }, byElement.Parameters.Skip(1).Select(parameter => parameter.Value).ToArray());
    }

    [Fact]
    public void A_list_of_references_becomes_IN_and_a_nullable_reference_tests_for_null()
    {
        using var store = CreateReferenceStore();
        Ref<Nomenclature>[] ids = [Guid.NewGuid(), Guid.NewGuid()];
        Ref<Currency> currency = Guid.NewGuid();

        var contained = store.Sql.SliceLast<Discount>(NoonMarch15, x => ids.Contains(x.Nomenclature));
        var noCurrency = store.Sql.SliceLast<Discount>(NoonMarch15, x => x.Currency == null);
        var byCurrency = store.Sql.SliceLast<Discount>(NoonMarch15, x => x.Currency == currency);

        Assert.Equal("""AND ("nomenclature" IN (@p1, @p2))""", Condition(contained.Text));
        Assert.Equal(ids.Select(id => (object?)id.Id).ToArray(), contained.Parameters.Skip(1).Select(parameter => parameter.Value).ToArray());
        Assert.Equal("""AND ("currency" IS NULL)""", Condition(noCurrency.Text));
        Assert.Equal("""AND ("currency" = @p1)""", Condition(byCurrency.Text));
        Assert.Equal(currency.Id, byCurrency.Parameters[1].Value);
    }

    // The condition part of a statement: from the first AND to the end of its line.
    private static string Condition(string text)
    {
        var start = text.IndexOf(" AND (", StringComparison.Ordinal) + 1;
        Assert.True(start > 0, text);
        return text[start..text.IndexOf('\n', start)];
    }

    // The first line of a statement: its SELECT list.
    private static string Head(string text) => text[..text.IndexOf('\n')];
}
