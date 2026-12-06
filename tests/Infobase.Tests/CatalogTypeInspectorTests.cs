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
    public void A_requisite_can_be_a_reference_and_names_its_catalog()
    {
        var requisites = CatalogTypeInspector.Inspect(typeof(Deal)).Requisites;

        Assert.Equal("uuid", requisites[0].SqlType);
        Assert.Equal(typeof(Ref<Partner>), requisites[0].ClrType);
        Assert.Equal(typeof(Partner), requisites[0].Reference);
        Assert.Equal("uuid", requisites[1].SqlType);
        Assert.Equal(typeof(Ref<Currency>?), requisites[1].ClrType);
        Assert.Equal(typeof(Currency), requisites[1].Reference);
        Assert.Null(CatalogTypeInspector.Inspect(typeof(Partner)).Requisites[0].Reference);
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

    [Fact]
    public void A_catalog_with_predefined_elements_stores_their_names_and_keeps_its_declarations()
    {
        var definition = CatalogTypeInspector.Inspect(typeof(Currency));

        Assert.True(definition.HasPredefined);
        Assert.Equal(["Usd", "Eur"], definition.Predefined.Select(element => element.Name));
        Assert.Equal(("USD", "US dollar"), (definition.Predefined[0].Element.Code, definition.Predefined[0].Element.Description));
        Assert.Null(definition.Predefined[0].Parent);
        Assert.Null(definition.Predefined[0].Owner);
        Assert.Equal(["id", "code", "description", "deletion_mark", "predefined"], definition.Columns);
    }

    [Fact]
    public void A_catalog_without_predefined_elements_stores_no_names()
    {
        var definition = CatalogTypeInspector.Inspect(typeof(Country));

        Assert.False(definition.HasPredefined);
        Assert.Empty(definition.Predefined);
        Assert.Equal(["id", "description", "deletion_mark"], definition.Columns);
    }

    [Fact]
    public void A_predefined_element_knows_its_parent_and_its_owner_by_the_name_of_their_declarations()
    {
        var paper = CatalogTypeInspector.Inspect(typeof(Category)).Predefined[1];
        var front = CatalogTypeInspector.Inspect(typeof(Wheel)).Predefined[0];

        Assert.Equal("Paper", paper.Name);
        Assert.Equal("Office", paper.Parent);
        Assert.Equal("Front", front.Name);
        Assert.Equal("Truck", front.Owner);
    }

    [Theory]
    [InlineData(typeof(InstanceDeclaration), "One")]
    [InlineData(typeof(PrivateDeclaration), "One")]
    [InlineData(typeof(OtherTypeDeclaration), "One")]
    [InlineData(typeof(BaseTypeDeclaration), "One")]
    public void A_declaration_must_be_a_public_static_property_answering_an_element_of_the_class(Type type, string name) =>
        Assert.Equal(
            $"The predefined element '{name}' of '{type.FullName}' must be a public static property with a public getter "
            + "that answers an element of the class.",
            Error(type));

    [Fact]
    public void A_declaration_that_answers_null_is_rejected() =>
        Assert.Equal(
            $"The predefined element 'Nothing' of '{typeof(NullDeclaration).FullName}' answers null: it is an element of the class, as an insert takes it.",
            Error(typeof(NullDeclaration)));

    [Fact]
    public void A_declaration_whose_property_throws_is_rejected_with_the_error_of_the_property() =>
        Assert.Equal(
            $"The predefined element 'Broken' of '{typeof(ThrowingDeclaration).FullName}' cannot be read from its property: The property is broken.",
            Error(typeof(ThrowingDeclaration)));

    [Fact]
    public void A_parent_by_name_needs_a_hierarchical_catalog() =>
        Assert.Equal(
            "The predefined element 'Leaf' of the catalog 'flat_with_parent' has the parent 'Root', and the catalog is not hierarchical.",
            Error(typeof(FlatWithParent)));

    [Fact]
    public void A_parent_by_name_needs_a_declaration_of_the_catalog() =>
        Assert.Equal(
            "The predefined element 'Leaf' of the catalog 'unknown_parent' has the parent 'Root', which is not a predefined element of the catalog.",
            Error(typeof(UnknownParent)));

    [Fact]
    public void A_predefined_element_cannot_be_its_own_parent() =>
        Assert.Equal(
            "The predefined element 'Leaf' of the catalog 'own_parent' cannot be its own parent.",
            Error(typeof(OwnParent)));

    [Fact]
    public void Predefined_elements_cannot_be_parents_of_one_another_in_a_circle() =>
        Assert.Equal(
            "The predefined elements of the catalog 'parent_circle' are parents of one another in a circle: "
            + "'One' is under 'Two' and 'Two' under 'One'.",
            Error(typeof(ParentCircle)));

    [Fact]
    public void A_parent_by_name_is_a_group_where_only_a_group_can_be_a_parent() =>
        Assert.Equal(
            "The predefined element 'Leaf' of the catalog 'element_as_parent' has the parent 'NotAGroup', which is not a group of the catalog: "
            + "only a group can be a parent there.",
            Error(typeof(ElementAsParent)));

    [Fact]
    public void An_owner_by_name_needs_an_owned_catalog() =>
        Assert.Equal(
            "The predefined element 'One' of the catalog 'unowned_with_owner' has the owner 'Something', and the catalog has no owner.",
            Error(typeof(UnownedWithOwner)));

    [Fact]
    public void A_parent_is_given_by_a_name_or_by_an_id_never_by_both() =>
        Assert.Equal(
            "The predefined element 'Leaf' of the catalog 'parent_twice' gives a parent in its attribute and in its element: one of them.",
            Error(typeof(ParentTwice)));

    [Fact]
    public void An_owner_is_given_by_a_name_or_by_an_id_never_by_both() =>
        Assert.Equal(
            "The predefined element 'One' of the catalog 'owner_twice' gives an owner in its attribute and in its element: one of them.",
            Error(typeof(OwnerTwice)));

    [Fact]
    public void Two_predefined_elements_cannot_have_one_id() =>
        Assert.Equal(
            $"The predefined elements 'First' and 'Second' of the catalog 'one_id' have one id '{OneId.Given}': one id, one element.",
            Error(typeof(OneId)));

    [Fact]
    public void Two_predefined_elements_cannot_have_one_code_in_their_code_series() =>
        Assert.Equal(
            "The predefined elements 'First' and 'Second' of the catalog 'one_code' have one code 'USD': one code, one element in its code series.",
            Error(typeof(OneCode)));

    [Fact]
    public void A_predefined_element_is_checked_as_an_insert_checks_an_element()
    {
        // The id is given by the declaration, so that the sentence of the insert names it and not one the check made up.
        var error = Error(typeof(FreeElement));

        Assert.Equal(
            $"The predefined element 'Free' of the catalog 'free_element' cannot be written: The catalog 'free_element' has a code, "
            + $"and the code of the element '{FreeElement.Given}' is empty: every element of a catalog with a code has one.",
            error);
    }

    [Fact]
    public void A_predefined_element_of_an_owned_catalog_has_an_owner() =>
        Assert.Equal(
            $"The predefined element 'One' of the catalog 'no_owner' cannot be written: The catalog 'no_owner' is owned, and every element "
            + $"of it has an owner: the element '{NoOwner.Given}' has none.",
            Error(typeof(NoOwner)));

    [Fact]
    public void A_requisite_cannot_take_the_column_of_the_names_of_the_predefined_elements() =>
        Assert.Equal(
            "The field 'Name' maps to the column 'predefined', which every catalog table uses for its own columns.",
            Error(typeof(PredefinedColumn)));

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

    // A property of an instance marked like a declaration declares nothing, and is refused rather than left out.
    [Catalog("instance_declaration")]
    private sealed class InstanceDeclaration : CatalogElement
    {
        [Predefined]
        public InstanceDeclaration One { get; } = new();
    }

    [Catalog("private_declaration")]
    private sealed class PrivateDeclaration : CatalogElement
    {
        [Predefined]
        private static PrivateDeclaration One => new();
    }

    [Catalog("other_type_declaration")]
    private sealed class OtherTypeDeclaration : CatalogElement
    {
        [Predefined]
        public static Country One => new();
    }

    // The base class is not the class of the element: a declaration answers an element of the class itself.
    [Catalog("base_type_declaration")]
    private sealed class BaseTypeDeclaration : CatalogElement
    {
        [Predefined]
        public static CatalogElement One => new BaseTypeDeclaration();
    }

    [Catalog("null_declaration")]
    private sealed class NullDeclaration : CatalogElement
    {
        [Predefined]
        public static NullDeclaration? Nothing => null;
    }

    [Catalog("throwing")]
    private sealed class ThrowingDeclaration : CatalogElement
    {
        [Predefined]
        public static ThrowingDeclaration Broken => throw new InvalidOperationException("The property is broken.");
    }

    [Catalog("flat_with_parent")]
    private sealed class FlatWithParent : CatalogElement
    {
        [Predefined]
        public static FlatWithParent Root => new();

        [Predefined(Parent = nameof(Root))]
        public static FlatWithParent Leaf => new();
    }

    [Catalog("unknown_parent", Hierarchy = CatalogHierarchy.Elements)]
    private sealed class UnknownParent : CatalogElement
    {
        [Predefined(Parent = "Root")]
        public static UnknownParent Leaf => new();
    }

    [Catalog("own_parent", Hierarchy = CatalogHierarchy.Elements)]
    private sealed class OwnParent : CatalogElement
    {
        [Predefined(Parent = nameof(Leaf))]
        public static OwnParent Leaf => new();
    }

    [Catalog("parent_circle", Hierarchy = CatalogHierarchy.Elements)]
    private sealed class ParentCircle : CatalogElement
    {
        [Predefined(Parent = nameof(Two))]
        public static ParentCircle One => new();

        [Predefined(Parent = nameof(One))]
        public static ParentCircle Two => new();
    }

    [Catalog("element_as_parent", Hierarchy = CatalogHierarchy.GroupsAndElements)]
    private sealed class ElementAsParent : CatalogElement
    {
        [Predefined]
        public static ElementAsParent NotAGroup => new();

        [Predefined(Parent = nameof(NotAGroup))]
        public static ElementAsParent Leaf => new();
    }

    [Catalog("unowned_with_owner")]
    private sealed class UnownedWithOwner : CatalogElement
    {
        [Predefined(Owner = "Something")]
        public static UnownedWithOwner One => new();
    }

    [Catalog("parent_twice", Hierarchy = CatalogHierarchy.Elements)]
    private sealed class ParentTwice : CatalogElement
    {
        [Predefined]
        public static ParentTwice Root => new();

        [Predefined(Parent = nameof(Root))]
        public static ParentTwice Leaf => new() { Parent = Guid.NewGuid() };
    }

    [Catalog("owner_twice", Owner = typeof(Country))]
    private sealed class OwnerTwice : CatalogElement
    {
        [Predefined(Owner = "Something")]
        public static OwnerTwice One => new() { Owner = Guid.NewGuid() };
    }

    [Catalog("no_owner", Owner = typeof(Country))]
    private sealed class NoOwner : CatalogElement
    {
        private static readonly Guid _given = Guid.NewGuid();

        [Predefined]
        public static NoOwner One => new() { Id = _given };

        public static Guid Given => _given;
    }

    [Catalog("one_id")]
    private sealed class OneId : CatalogElement
    {
        private static readonly Guid _given = Guid.NewGuid();

        [Predefined]
        public static OneId First => new() { Id = _given };

        [Predefined]
        public static OneId Second => new() { Id = _given };

        public static Guid Given => _given;
    }

    [Catalog("one_code", CodeLength = 3)]
    private sealed class OneCode : CatalogElement
    {
        [Predefined]
        public static OneCode First => new() { Code = "USD" };

        [Predefined]
        public static OneCode Second => new() { Code = "USD" };
    }

    [Catalog("free_element", CodeLength = 3)]
    private sealed class FreeElement : CatalogElement
    {
        private static readonly Guid _given = Guid.NewGuid();

        [Predefined]
        public static FreeElement Free => new() { Id = _given };

        public static Guid Given => _given;
    }

    [Catalog("predefined_column")]
    private sealed class PredefinedColumn : CatalogElement
    {
        [Requisite(ColumnName = "predefined")]
        public string? Name { get; set; }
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
