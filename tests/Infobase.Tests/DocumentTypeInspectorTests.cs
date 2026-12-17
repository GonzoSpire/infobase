using Infobase.Catalogs;
using Infobase.Documents;
using Infobase.Registers;
using Infobase.Tests.Samples;

namespace Infobase.Tests;

public sealed class DocumentTypeInspectorTests
{
    [Fact]
    public void A_document_kind_with_numbers_within_a_year_stores_the_period_of_the_number()
    {
        var definition = DocumentTypeInspector.Inspect(typeof(Receipt));

        Assert.Equal("document_receipts", definition.Name);
        Assert.Equal(typeof(Receipt), definition.DocumentType);
        Assert.Equal(11, definition.NumberLength);
        Assert.Equal(NumberPeriodicity.Year, definition.NumberPeriodicity);
        Assert.True(definition.HasNumbers);
        Assert.True(definition.HasPeriodicNumbers);
        Assert.Equal(["id", "number", "number_period", "date", "posted", "deletion_mark", "store"], definition.Columns);
        Assert.Equal("\"doc\".\"document_receipts\"", definition.QuotedTableName);
        Assert.Empty(definition.Registers);
    }

    [Fact]
    public void A_document_kind_with_numbers_across_it_stores_no_period_of_the_number()
    {
        var definition = DocumentTypeInspector.Inspect(typeof(Payment));

        Assert.Equal(NumberPeriodicity.NonPeriodic, definition.NumberPeriodicity);
        Assert.True(definition.HasNumbers);
        Assert.False(definition.HasPeriodicNumbers);
        Assert.Equal(["id", "number", "date", "posted", "deletion_mark"], definition.Columns);
        Assert.Empty(definition.Requisites);
    }

    [Fact]
    public void A_document_kind_without_numbers_stores_the_date_and_needs_no_period()
    {
        var definition = DocumentTypeInspector.Inspect(typeof(Adjustment));

        Assert.Equal(0, definition.NumberLength);
        Assert.False(definition.HasNumbers);
        Assert.False(definition.HasPeriodicNumbers);
        Assert.Equal(NumberPeriodicity.NonPeriodic, definition.NumberPeriodicity);
        Assert.Equal(["id", "date", "posted", "deletion_mark", "corrects", "invoice"], definition.Columns);
    }

    [Fact]
    public void A_requisite_can_be_a_reference_and_names_its_catalog_or_its_document_kind()
    {
        var store = DocumentTypeInspector.Inspect(typeof(Receipt));
        var warehouse = store.Requisites[0];
        var correction = DocumentTypeInspector.Inspect(typeof(Adjustment)).Requisites[0];

        Assert.Equal("Store", warehouse.PropertyName);
        Assert.Equal("uuid", warehouse.SqlType);
        Assert.Equal(typeof(Ref<Warehouse>), warehouse.ClrType);
        Assert.Equal(typeof(Warehouse), warehouse.Reference);
        Assert.Equal("Corrects", correction.PropertyName);
        Assert.Equal("uuid", correction.SqlType);
        Assert.Equal(typeof(Ref<Receipt>?), correction.ClrType);
        Assert.Equal(typeof(Receipt), correction.Reference);
    }

    [Fact]
    public void A_class_without_a_document_attribute_is_rejected() => Assert.Equal(
        "'Infobase.Tests.DocumentTypeInspectorTests+Unmarked' has no [Document] attribute.",
        Error(typeof(Unmarked)));

    [Fact]
    public void A_class_with_a_document_and_a_catalog_attribute_is_rejected() =>
        Assert.Contains("has both [Document] and [Catalog]", Error(typeof(BothCatalog)));

    [Fact]
    public void A_class_with_a_document_and_a_register_attribute_is_rejected() =>
        Assert.Contains("has both [Document] and a register attribute", Error(typeof(BothRegister)));

    [Fact]
    public void The_catalog_inspector_refuses_a_class_marked_as_a_document_kind_too() =>
        Assert.Contains("has both [Catalog] and [Document]", CatalogError(typeof(BothCatalog)));

    [Fact]
    public void A_document_kind_must_inherit_Document() => Assert.Contains("must inherit Document", Error(typeof(WrongBase)));

    [Fact]
    public void A_document_kind_without_a_parameterless_constructor_is_rejected() =>
        Assert.Contains("public parameterless constructor", Error(typeof(NoConstructor)));

    [Fact]
    public void An_abstract_document_class_is_rejected() => Assert.Contains("non-abstract class", Error(typeof(AbstractKind)));

    [Theory]
    [InlineData(typeof(UpperCaseName))]
    [InlineData(typeof(LongName))]
    public void A_name_outside_the_pattern_is_rejected(Type type) => Assert.Contains("must start with a lowercase letter", Error(type));

    [Fact]
    public void A_name_of_53_characters_is_accepted() =>
        Assert.Equal(53, DocumentTypeInspector.Inspect(typeof(LongestName)).Name.Length);

    [Fact]
    public void A_negative_length_of_the_number_is_rejected() => Assert.Contains("has a negative length", Error(typeof(NegativeLength)));

    [Fact]
    public void A_period_of_the_number_without_numbers_is_rejected() =>
        Assert.Contains("has the number periodicity Month and no number", Error(typeof(PeriodWithoutNumbers)));

    [Fact]
    public void A_requisite_cannot_take_a_column_every_document_table_has_for_its_own() => Assert.Equal(
        "The field 'Period' maps to the column 'number_period', which every document table uses for its own columns.",
        Error(typeof(PeriodColumn)));

    [Fact]
    public void A_field_of_a_document_is_a_requisite_alone() => Assert.Equal(
        "The field 'Store' is marked with 'DimensionAttribute': a field of a document is a requisite.",
        NotSupported(typeof(DimensionField)));

    [Fact]
    public void A_requisite_of_an_unsupported_type_is_rejected() =>
        Assert.Contains("is not supported for a field of a record or of an element", NotSupported(typeof(Unsupported)));

    private static string Error(Type type) =>
        Assert.Throws<InvalidOperationException>(() => DocumentTypeInspector.Inspect(type)).Message;

    private static string NotSupported(Type type) =>
        Assert.Throws<NotSupportedException>(() => DocumentTypeInspector.Inspect(type)).Message;

    private static string CatalogError(Type type) =>
        Assert.Throws<InvalidOperationException>(() => CatalogTypeInspector.Inspect(type)).Message;

    private sealed class Unmarked : Document
    {
    }

    [Document("both")]
    [Catalog("both")]
    private sealed class BothCatalog : Document
    {
    }

    [Document("both")]
    [InformationRegister("both_records", Periodicity = RegisterPeriodicity.Day)]
    private sealed class BothRegister : Document
    {
    }

    [Document("wrong_base")]
    private sealed class WrongBase
    {
    }

    [Document("no_constructor")]
    private sealed class NoConstructor : Document
    {
        private NoConstructor(int number)
        {
        }
    }

    [Document("abstract")]
    private abstract class AbstractKind : Document
    {
    }

    [Document("Upper")]
    private sealed class UpperCaseName : Document
    {
    }

    // Fifty-four characters: one more than the index of the numbers leaves room for.
    [Document("a01234567890123456789012345678901234567890123456789bcd")]
    private sealed class LongName : Document
    {
    }

    // Fifty-three characters: "ux_" and "_number" bring the name of the index to 63 bytes, the most PostgreSQL gives an identifier.
    [Document("a01234567890123456789012345678901234567890123456789bc", NumberLength = 11)]
    private sealed class LongestName : Document
    {
    }

    [Document("negative", NumberLength = -1)]
    private sealed class NegativeLength : Document
    {
    }

    [Document("period_without_numbers", NumberPeriodicity = NumberPeriodicity.Month)]
    private sealed class PeriodWithoutNumbers : Document
    {
    }

    [Document("period_column")]
    private sealed class PeriodColumn : Document
    {
        [Requisite(ColumnName = "number_period")]
        public int Period { get; set; }
    }

    [Document("dimension_field")]
    private sealed class DimensionField : Document
    {
        [Dimension]
        public Guid Store { get; set; }
    }

    [Document("unsupported")]
    private sealed class Unsupported : Document
    {
        [Requisite]
        public Uri? Address { get; set; }
    }
}
