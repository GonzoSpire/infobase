using Infobase.Catalogs;
using Infobase.Registers;
using Infobase.Tests.Samples;

namespace Infobase.Tests;

public sealed class CatalogTypeInspectorTests
{
    [Fact]
    public void A_catalog_of_groups_and_elements_stores_the_parent_and_the_kind()
    {
        var definition = CatalogTypeInspector.Inspect(typeof(Nomenclature));

        Assert.Equal("nomenclature", definition.Name);
        Assert.Equal(typeof(Nomenclature), definition.ElementType);
        Assert.Equal(CatalogHierarchy.GroupsAndElements, definition.Hierarchy);
        Assert.True(definition.IsHierarchical);
        Assert.True(definition.HasGroups);
        Assert.False(definition.IsOwned);
        Assert.Null(definition.OwnerType);
        Assert.Equal(11, definition.CodeLength);
        Assert.Equal(150, definition.DescriptionLength);
        Assert.Equal(CodeSeries.WholeCatalog, definition.CodeSeries);
        Assert.Equal(
            ["id", "code", "description", "parent", "is_group", "deletion_mark", "article", "default_unit", "service"],
            definition.Columns);
        Assert.Equal("\"cat\".\"nomenclature\"", definition.QuotedTableName);
    }

    [Fact]
    public void An_owned_catalog_stores_the_owner_and_knows_its_class()
    {
        var definition = CatalogTypeInspector.Inspect(typeof(Unit));

        Assert.Equal(typeof(Nomenclature), definition.OwnerType);
        Assert.True(definition.IsOwned);
        Assert.False(definition.IsHierarchical);
        Assert.Equal(CodeSeries.WithinOwner, definition.CodeSeries);
        Assert.Equal(["id", "code", "description", "owner", "deletion_mark", "factor"], definition.Columns);
    }

    [Fact]
    public void A_hierarchy_of_elements_stores_the_parent_and_no_kind()
    {
        var definition = CatalogTypeInspector.Inspect(typeof(Job));

        Assert.Equal(CatalogHierarchy.Elements, definition.Hierarchy);
        Assert.True(definition.IsHierarchical);
        Assert.False(definition.HasGroups);
        Assert.Equal(["id", "code", "description", "parent", "deletion_mark", "due"], definition.Columns);
        Assert.Equal("date", definition.Requisites[0].SqlType);
    }

    [Fact]
    public void A_catalog_with_no_settings_has_a_description_alone()
    {
        var definition = CatalogTypeInspector.Inspect(typeof(Country));

        Assert.Equal(CatalogHierarchy.None, definition.Hierarchy);
        Assert.False(definition.HasCode);
        Assert.Equal(CodeSeries.None, definition.CodeSeries);
        Assert.True(definition.HasDescription);
        Assert.Empty(definition.Requisites);
        Assert.Equal(["id", "description", "deletion_mark"], definition.Columns);
    }

    [Fact]
    public void A_requisite_can_name_its_column()
    {
        var field = CatalogTypeInspector.Inspect(typeof(Partner)).Requisites[0];

        Assert.Equal("Lead", field.PropertyName);
        Assert.Equal("manager_id", field.ColumnName);
        Assert.Equal("\"manager_id\"", field.QuotedColumnName);
        Assert.Equal("uuid", field.SqlType);
        Assert.Equal(typeof(Guid), field.ClrType);
    }

    [Fact]
    public void An_enumeration_requisite_is_stored_as_its_underlying_integer()
    {
        var definition = CatalogTypeInspector.Inspect(typeof(Offer));

        Assert.Equal(["id", "code", "description", "deletion_mark", "kind", "delivery"], definition.Columns);
        Assert.Equal("integer", definition.Requisites[0].SqlType);
        Assert.Equal(typeof(OfferKind), definition.Requisites[0].ClrType);
        Assert.Equal("smallint", definition.Requisites[1].SqlType);
        Assert.Equal(typeof(DeliveryWay?), definition.Requisites[1].ClrType);
    }

    [Fact]
    public void A_class_without_a_catalog_attribute_is_rejected() => Assert.Contains("has no [Catalog]", Error(typeof(Unmarked)));

    [Fact]
    public void A_class_with_a_catalog_and_a_register_attribute_is_rejected() => Assert.Contains("has both", Error(typeof(Both)));

    [Fact]
    public void A_catalog_must_inherit_CatalogElement() => Assert.Contains("must inherit CatalogElement", Error(typeof(WrongBase)));

    [Fact]
    public void A_catalog_without_a_parameterless_constructor_is_rejected() =>
        Assert.Contains("public parameterless constructor", Error(typeof(NoConstructor)));

    [Theory]
    [InlineData(typeof(UpperCaseName))]
    [InlineData(typeof(LongName))]
    public void A_name_outside_the_pattern_is_rejected(Type type) => Assert.Contains("must start with a lowercase letter", Error(type));

    [Fact]
    public void A_code_series_without_a_code_is_rejected() =>
        Assert.Contains("has the code series WithinParent and no code", Error(typeof(SeriesWithoutCode)));

    [Fact]
    public void The_series_within_an_owner_needs_an_owner() =>
        Assert.Contains("WithinOwner and no owner", Error(typeof(OwnerSeriesWithoutOwner)));

    [Fact]
    public void The_series_within_a_parent_needs_a_hierarchy() =>
        Assert.Contains("WithinParent and no hierarchy", Error(typeof(ParentSeriesWithoutHierarchy)));

    [Fact]
    public void A_catalog_with_autonumbering_is_known_to_number_its_elements()
    {
        Assert.True(CatalogTypeInspector.Inspect(typeof(Warehouse)).HasAutonumbering);
        Assert.True(CatalogTypeInspector.Inspect(typeof(Unit)).HasAutonumbering);
        Assert.False(CatalogTypeInspector.Inspect(typeof(Partner)).HasAutonumbering);
    }

    [Fact]
    public void Autonumbering_without_a_code_is_rejected() =>
        Assert.Contains("has autonumbering and no code", Error(typeof(AutonumberingWithoutCode)));

    [Fact]
    public void Autonumbering_with_the_series_None_is_rejected() =>
        Assert.Contains("has autonumbering and the code series None", Error(typeof(NumberingWithoutSeries)));

    [Fact]
    public void A_negative_length_is_rejected() => Assert.Contains("has a negative length", Error(typeof(NegativeLength)));

    [Fact]
    public void A_requisite_needs_a_public_getter_and_setter() =>
        Assert.Contains("public getter and setter", Error(typeof(PrivateSetter)));

    [Fact]
    public void A_requisite_cannot_take_the_column_of_a_standard_attribute() =>
        Assert.Contains("which every catalog table uses for its own columns", Error(typeof(StandardColumn)));

    [Fact]
    public void A_requisite_cannot_take_the_column_under_which_the_readers_answer_the_version() =>
        Assert.Contains(
            "The field 'Stamp' maps to the column 'version', which every catalog table uses for its own columns.",
            Error(typeof(VersionColumn)));

    [Theory]
    [InlineData(typeof(PathColumn), "Path", "path")]
    [InlineData(typeof(VisitedColumn), "Seen", "visited")]
    [InlineData(typeof(TrailColumn), "Route", "trail")]
    public void A_requisite_cannot_take_the_name_the_reader_of_a_hierarchy_gives_a_column_of_its_own(Type type, string field, string column) =>
        Assert.Equal(
            $"The field '{field}' of '{type.FullName}' maps to the column '{column}', which the reader of a hierarchy of the library gives "
            + "to a column of its own query: give the field another ColumnName.",
            Error(type));

    [Fact]
    public void Two_requisites_cannot_share_a_column() => Assert.Contains("more than one field with the column 'first'", Error(typeof(Twice)));

    [Fact]
    public void A_dimension_is_no_requisite() =>
        Assert.Contains("a field of an element is a requisite",
            Assert.Throws<NotSupportedException>(() => CatalogTypeInspector.Inspect(typeof(WithDimension))).Message);

    [Fact]
    public void A_property_is_one_field() =>
        Assert.Contains("is marked with 2 field attributes: a property is one field",
            Error(typeof(TwoRoles)));

    [Fact]
    public void A_requisite_of_an_unsupported_type_is_rejected() =>
        Assert.Throws<NotSupportedException>(() => CatalogTypeInspector.Inspect(typeof(Unsupported)));

    [Fact]
    public void An_enumeration_of_long_is_stored_as_a_bigint() =>
        Assert.Equal("bigint", CatalogTypeInspector.Inspect(typeof(Wide)).Requisites[0].SqlType);

    [Theory]
    [InlineData(typeof(Tiny))]
    [InlineData(typeof(NullableTiny))]
    public void An_enumeration_of_an_underlying_type_that_is_no_field_type_is_rejected(Type type) =>
        Assert.Equal(
            $"The type 'TinyKind' is not supported for a field of a record or of an element. Use Guid, string, bool, short, int, long, "
            + "float, double, decimal, DateTimeOffset, DateTime or DateOnly, or an enumeration of short, int or long.",
            Assert.Throws<NotSupportedException>(() => CatalogTypeInspector.Inspect(type)).Message);

    private static string Error(Type type) =>
        Assert.Throws<InvalidOperationException>(() => CatalogTypeInspector.Inspect(type)).Message;

    private sealed class Unmarked : CatalogElement
    {
    }

    [Catalog("both")]
    [InformationRegister("both_records", Periodicity = RegisterPeriodicity.Day)]
    private sealed class Both : CatalogElement
    {
    }

    [Catalog("wrong_base")]
    private sealed class WrongBase
    {
    }

    [Catalog("no_constructor")]
    private sealed class NoConstructor : CatalogElement
    {
        private NoConstructor(int code)
        {
        }
    }

    [Catalog("Upper")]
    private sealed class UpperCaseName : CatalogElement
    {
    }

    // Fifty-four characters: one more than the indexes derived from it leave room for.
    [Catalog("a01234567890123456789012345678901234567890123456789bcd")]
    private sealed class LongName : CatalogElement
    {
    }

    [Catalog("series_without_code", CodeSeries = CodeSeries.WithinParent, Hierarchy = CatalogHierarchy.Elements)]
    private sealed class SeriesWithoutCode : CatalogElement
    {
    }

    [Catalog("owner_series_without_owner", CodeLength = 5, CodeSeries = CodeSeries.WithinOwner)]
    private sealed class OwnerSeriesWithoutOwner : CatalogElement
    {
    }

    [Catalog("parent_series_without_hierarchy", CodeLength = 5, CodeSeries = CodeSeries.WithinParent)]
    private sealed class ParentSeriesWithoutHierarchy : CatalogElement
    {
    }

    [Catalog("autonumbering_without_code", Autonumbering = true)]
    private sealed class AutonumberingWithoutCode : CatalogElement
    {
    }

    [Catalog("numbering_without_series", CodeLength = 5, CodeSeries = CodeSeries.None, Autonumbering = true)]
    private sealed class NumberingWithoutSeries : CatalogElement
    {
    }

    [Catalog("negative", CodeLength = -1)]
    private sealed class NegativeLength : CatalogElement
    {
    }

    [Catalog("private_setter")]
    private sealed class PrivateSetter : CatalogElement
    {
        [Requisite]
        public string? Note { get; private set; }
    }

    [Catalog("standard_column")]
    private sealed class StandardColumn : CatalogElement
    {
        [Requisite(ColumnName = "code")]
        public string? Number { get; set; }
    }

    // The readers answer the version of a row under this name.
    [Catalog("version_column")]
    private sealed class VersionColumn : CatalogElement
    {
        [Requisite(ColumnName = "version")]
        public long Stamp { get; set; }
    }

    // The reader of a hierarchy gives these names to the columns of its own recursive query: the snake_case form of the
    // property hits the first without a ColumnName of its own.
    [Catalog("path_column")]
    private sealed class PathColumn : CatalogElement
    {
        [Requisite]
        public string? Path { get; set; }
    }

    [Catalog("visited_column")]
    private sealed class VisitedColumn : CatalogElement
    {
        [Requisite(ColumnName = "visited")]
        public bool Seen { get; set; }
    }

    [Catalog("trail_column")]
    private sealed class TrailColumn : CatalogElement
    {
        [Requisite(ColumnName = "trail")]
        public string? Route { get; set; }
    }

    [Catalog("twice")]
    private sealed class Twice : CatalogElement
    {
        [Requisite]
        public string? First { get; set; }

        [Requisite(ColumnName = "first")]
        public string? Second { get; set; }
    }

    [Catalog("dimension")]
    private sealed class WithDimension : CatalogElement
    {
        [Dimension]
        public Guid Warehouse { get; set; }
    }

    [Catalog("two_roles")]
    private sealed class TwoRoles : CatalogElement
    {
        [Requisite]
        [Dimension]
        public Guid Warehouse { get; set; }
    }

    [Catalog("unsupported")]
    private sealed class Unsupported : CatalogElement
    {
        [Requisite]
        public Uri? Address { get; set; }
    }

    private enum LongKind : long
    {
        First,
    }

    private enum TinyKind : byte
    {
        First,
    }

    [Catalog("wide")]
    private sealed class Wide : CatalogElement
    {
        [Requisite]
        public LongKind Kind { get; set; }
    }

    [Catalog("tiny")]
    private sealed class Tiny : CatalogElement
    {
        [Requisite]
        public TinyKind Kind { get; set; }
    }

    [Catalog("nullable_tiny")]
    private sealed class NullableTiny : CatalogElement
    {
        [Requisite]
        public TinyKind? Kind { get; set; }
    }
}
