namespace Infobase.Tests;

public sealed class NamingTests
{
    [Theory]
    [InlineData("PriceType", "price_type")]
    [InlineData("Nomenclature", "nomenclature")]
    [InlineData("NomenclatureID", "nomenclature_id")]
    [InlineData("ID", "id")]
    [InlineData("XMLParser", "xml_parser")]
    [InlineData("QuantityBalanceBegin", "quantity_balance_begin")]
    public void SnakeCase_splits_words_at_case_boundaries(string name, string expected)
    {
        Assert.Equal(expected, Naming.SnakeCase(name));
    }
}
