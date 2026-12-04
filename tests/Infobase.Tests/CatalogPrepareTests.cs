using Infobase.Catalogs;
using Infobase.Metadata;
using Infobase.Tests.Samples;

namespace Infobase.Tests;

public sealed class CatalogPrepareTests
{
    private static InfobaseModel Model() => new InfobaseStore(options => options
        .WithConnectionString("Host=localhost")
        .Catalog<Nomenclature>()
        .Catalog<Unit>()
        .Catalog<Country>()).Model;

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_group_may_have_no_code_and_an_empty_one_is_left_out(bool inserting)
    {
        var element = new Nomenclature { Id = Guid.NewGuid(), Description = "Lenses", IsGroup = true, Code = "", Version = 1 };

        InfobaseSession.Prepare(Model().GetCatalog<Nomenclature>(), element, inserting);

        Assert.Null(element.Code);
    }

    [Fact]
    public void An_element_of_a_catalog_with_a_code_still_needs_one()
    {
        var element = new Nomenclature { Id = Guid.NewGuid(), Description = "Lens" };

        var error = Assert.Throws<InvalidOperationException>(
            () => InfobaseSession.Prepare(Model().GetCatalog<Nomenclature>(), element, inserting: true));

        Assert.Contains($"the code of the element '{element.Id}' is empty", error.Message);
    }

    [Fact]
    public void An_object_that_claims_to_be_a_group_in_a_catalog_without_groups_is_an_element_and_needs_a_code()
    {
        var element = new Unit { Id = Guid.NewGuid(), Code = "", IsGroup = true, Owner = Guid.NewGuid() };

        var error = Assert.Throws<InvalidOperationException>(
            () => InfobaseSession.Prepare(Model().GetCatalog<Unit>(), element, inserting: true));

        // The kind is left out first: the catalog stores no groups, so the object cannot pass for one to escape its code.
        Assert.False(element.IsGroup);
        Assert.Contains($"the code of the element '{element.Id}' is empty", error.Message);
    }

    [Fact]
    public void A_group_with_a_code_keeps_it_and_a_code_too_long_is_refused_for_a_group_too()
    {
        var withCode = new Nomenclature { Id = Guid.NewGuid(), IsGroup = true, Code = "Lenses" };
        var tooLong = new Nomenclature { Id = Guid.NewGuid(), IsGroup = true, Code = "123456789012" };

        InfobaseSession.Prepare(Model().GetCatalog<Nomenclature>(), withCode, inserting: true);

        Assert.Equal("Lenses", withCode.Code);
        Assert.Contains("has at most 11",
            Assert.Throws<InvalidOperationException>(
                () => InfobaseSession.Prepare(Model().GetCatalog<Nomenclature>(), tooLong, inserting: true)).Message);
    }

    [Fact]
    public void An_update_needs_the_version_the_element_was_read_with()
    {
        var element = new Country { Id = Guid.NewGuid(), Description = "Belarus" };

        var error = Assert.Throws<InvalidOperationException>(
            () => InfobaseSession.Prepare(Model().GetCatalog<Country>(), element, inserting: false));

        Assert.Contains($"The element '{element.Id}' of the catalog 'countries' has no version", error.Message);

        element.Version = 42L;

        InfobaseSession.Prepare(Model().GetCatalog<Country>(), element, inserting: false);

        Assert.Equal("Belarus", element.Description);
    }
}
