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
        .Catalog<Job>()
        .Catalog<Country>()
        .Catalog<Warehouse>()
        .Catalog<Division>()
        .Catalog<Project>()
        .Catalog<Currency>()
        .Catalog<Ticket>()).Model;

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
        var element = new Ticket { Id = Guid.NewGuid(), Code = "", IsGroup = true, Owner = Guid.NewGuid() };

        var error = Assert.Throws<InvalidOperationException>(
            () => InfobaseSession.Prepare(Model().GetCatalog<Ticket>(), element, inserting: true));

        // The kind is left out first: the catalog stores no groups, so the object cannot pass for one to escape its code.
        Assert.False(element.IsGroup);
        Assert.Contains($"the code of the element '{element.Id}' is empty", error.Message);
    }

    [Fact]
    public void An_element_of_a_catalog_with_autonumbering_is_left_without_a_code_for_the_write_to_give_one()
    {
        var model = Model();
        var element = new Warehouse { Id = Guid.NewGuid(), Description = "Central" };
        var prefixed = new Unit { Id = Guid.NewGuid(), Owner = Guid.NewGuid(), CodePrefix = "AB" };
        var group = new Division { Id = Guid.NewGuid(), Description = "Sales", IsGroup = true };

        InfobaseSession.Prepare(model.GetCatalog<Warehouse>(), element, inserting: true);
        InfobaseSession.Prepare(model.GetCatalog<Unit>(), prefixed, inserting: true);
        InfobaseSession.Prepare(model.GetCatalog<Division>(), group, inserting: true);

        Assert.Null(element.Code);
        Assert.Equal("AB", prefixed.CodePrefix);
        Assert.Null(group.Code);

        // An empty prefix is no prefix, and an element with a code of its own keeps it: only an element to be numbered has its prefix checked.
        prefixed.CodePrefix = "";
        InfobaseSession.Prepare(model.GetCatalog<Unit>(), prefixed, inserting: true);
        Assert.Null(prefixed.CodePrefix);
        prefixed.Code = "00001";
        prefixed.CodePrefix = "TOO LONG FOR THE CODE";
        InfobaseSession.Prepare(model.GetCatalog<Unit>(), prefixed, inserting: true);
        Assert.Equal("00001", prefixed.Code);
        Assert.Equal("TOO LONG FOR THE CODE", prefixed.CodePrefix);

        // An update never numbers: an element stored without a code is refused as in any catalog.
        prefixed.Code = null;
        prefixed.Version = 1;
        Assert.Contains("is empty", Assert.Throws<InvalidOperationException>(
            () => InfobaseSession.Prepare(model.GetCatalog<Unit>(), prefixed, inserting: false)).Message);
    }

    [Fact]
    public void A_prefix_that_leaves_no_digit_is_refused_before_the_database_is_touched()
    {
        var element = new Unit { Id = Guid.NewGuid(), Owner = Guid.NewGuid(), CodePrefix = "ABCDE" };

        // The code of the unit has five characters: a prefix of five leaves no digit for the number.
        Assert.Contains($"The prefix 'ABCDE' of the code of the element '{element.Id}' leaves no digit in the code of the catalog 'units', which has at most 5 characters.",
            Assert.Throws<InvalidOperationException>(
                () => InfobaseSession.Prepare(Model().GetCatalog<Unit>(), element, inserting: true)).Message);
        Assert.Null(element.Code);

        var set = new[]
        {
            new Unit { Id = Guid.NewGuid(), Owner = Guid.NewGuid() },
            new Unit { Id = Guid.NewGuid(), Owner = Guid.NewGuid(), CodePrefix = "ABCD" },
            new Unit { Id = Guid.NewGuid(), Owner = Guid.NewGuid(), CodePrefix = "ABCDEF" },
        };
        var error = Assert.Throws<CatalogWriteException>(
            () => InfobaseSession.Prepare(Model().GetCatalog<Unit>(), set, inserting: true));

        // Elements left without a code are no double: the one refused is the one whose prefix leaves no digit.
        Assert.Equal([set[2].Id], error.Refused.Select(refusal => refusal.Id).ToArray());
        Assert.Contains("leaves no digit", error.Refused[0].Reason);
    }

    [Fact]
    public void A_prefix_is_left_out_of_a_catalog_without_autonumbering()
    {
        var element = new Nomenclature { Id = Guid.NewGuid(), Code = "00000000001", CodePrefix = "AB" };

        InfobaseSession.Prepare(Model().GetCatalog<Nomenclature>(), element, inserting: true);

        Assert.Equal("00000000001", element.Code);
        Assert.Null(element.CodePrefix);
    }

    [Fact]
    public void An_insert_leaves_the_name_of_a_predefined_element_out_however_the_object_is_marked()
    {
        var element = new Currency { Description = "Pound", Code = "GBP", Predefined = "Gbp" };

        InfobaseSession.Prepare(Model().GetCatalog<Currency>(), element, inserting: true);

        // A predefined element comes from its declaration alone: only a write of the predefined elements gives the name.
        Assert.Null(element.Predefined);
    }

    [Fact]
    public void An_update_keeps_the_name_of_the_predefined_element_the_object_was_read_with()
    {
        var element = new Currency { Id = Guid.NewGuid(), Code = "USD", Predefined = "Usd", Version = 3 };

        InfobaseSession.Prepare(Model().GetCatalog<Currency>(), element, inserting: false);

        Assert.Equal("Usd", element.Predefined);
    }

    [Fact]
    public void A_catalog_that_declares_no_predefined_element_leaves_the_name_out()
    {
        var element = new Warehouse { Id = Guid.NewGuid(), Code = "000001", Predefined = "Central", Version = 1 };

        InfobaseSession.Prepare(Model().GetCatalog<Warehouse>(), element, inserting: false);

        Assert.Null(element.Predefined);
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

    [Fact]
    public void A_set_with_a_null_element_is_refused_and_an_empty_one_is_nothing_to_write()
    {
        var catalog = Model().GetCatalog<Nomenclature>();

        Assert.Equal("The set has a null element at position 2.",
            Assert.Throws<InvalidOperationException>(
                () => InfobaseSession.Prepare(catalog, new Nomenclature[] { new(), null! }, inserting: true)).Message);
        InfobaseSession.Prepare(catalog, Array.Empty<Nomenclature>(), inserting: true);
        InfobaseSession.Prepare(Model().GetCatalog<Country>(), Array.Empty<(Guid Id, long Version)>());
    }

    [Fact]
    public void A_set_with_two_elements_of_one_id_is_refused_before_the_database_is_touched()
    {
        var first = new Nomenclature { Id = Guid.NewGuid(), Code = "00000000001" };
        var second = new Nomenclature { Id = first.Id, Code = "00000000002" };

        var error = Assert.Throws<CatalogWriteException>(
            () => InfobaseSession.Prepare(Model().GetCatalog<Nomenclature>(), new[] { first, second }, inserting: true));

        // Both elements of the id are refused, each with the id named.
        var reason = $"The set has more than one element with the id '{first.Id}' in the catalog 'nomenclature': one id, one element.";
        Assert.Equal("nomenclature", error.CatalogName);
        Assert.Equal([first.Id, first.Id], error.Refused.Select(refusal => refusal.Id).ToArray());
        Assert.Equal([reason, reason], error.Refused.Select(refusal => refusal.Reason).ToArray());
        Assert.Same(second, error.Refused[1].Element);
        Assert.Equal($"Nothing was written to the catalog 'nomenclature': 1 of 2 elements is refused. {reason} {reason}", error.Message);
    }

    [Fact]
    public void A_set_with_one_code_twice_is_refused_by_the_series_of_the_catalog()
    {
        var model = Model();
        var owner = Guid.NewGuid();
        var other = Guid.NewGuid();
        var jobs = new[] { new Job { Id = Guid.NewGuid(), Code = "A" }, new Job { Id = Guid.NewGuid(), Code = "A" } };

        // The elements of the root are one series in WithinParent.
        Assert.Contains("The set has more than one element with the code 'A' among the elements of the root of the catalog 'jobs': one code, one element.",
            Assert.Throws<CatalogWriteException>(() => InfobaseSession.Prepare(model.GetCatalog<Job>(), jobs, inserting: true)).Message);

        var units = new[]
        {
            new Unit { Id = Guid.NewGuid(), Code = "00001", Owner = owner },
            new Unit { Id = Guid.NewGuid(), Code = "00001", Owner = owner },
            new Unit { Id = Guid.NewGuid(), Code = "00001", Owner = other },
        };

        // The elements of one owner are one series in WithinOwner: the third unit, of another owner, is not in it.
        var error = Assert.Throws<CatalogWriteException>(() => InfobaseSession.Prepare(model.GetCatalog<Unit>(), units, inserting: true));

        Assert.Equal([units[0].Id, units[1].Id], error.Refused.Select(refusal => refusal.Id).ToArray());
        Assert.All(error.Refused, refusal => Assert.Contains($"among the elements of the owner '{owner}' in the catalog 'units'", refusal.Reason));

        // Under another parent, or of another owner, the same code is the code of another element.
        jobs[1].Parent = Guid.NewGuid();
        InfobaseSession.Prepare(model.GetCatalog<Job>(), jobs, inserting: true);
        InfobaseSession.Prepare(model.GetCatalog<Unit>(), new[] { units[0], units[2] }, inserting: true);

        // The whole catalog is one series by default.
        var elements = new[] { new Nomenclature { Id = Guid.NewGuid(), Code = "A" }, new Nomenclature { Id = Guid.NewGuid(), Code = "A" } };
        Assert.Equal(2, Assert.Throws<CatalogWriteException>(
            () => InfobaseSession.Prepare(model.GetCatalog<Nomenclature>(), elements, inserting: true)).Refused.Count);
    }

    [Fact]
    public void Two_groups_of_a_set_without_a_code_are_no_double()
    {
        var groups = new[]
        {
            new Nomenclature { Id = Guid.NewGuid(), IsGroup = true, Code = "" },
            new Nomenclature { Id = Guid.NewGuid(), IsGroup = true, Code = null! },
        };

        InfobaseSession.Prepare(Model().GetCatalog<Nomenclature>(), groups, inserting: true);

        Assert.All(groups, group => Assert.Null(group.Code));
    }

    [Fact]
    public void A_parent_written_in_the_same_set_is_refused_on_an_insert_and_on_an_update()
    {
        var catalog = Model().GetCatalog<Nomenclature>();
        var group = new Nomenclature { Id = Guid.NewGuid(), IsGroup = true, Description = "Lenses" };
        var element = new Nomenclature { Id = Guid.NewGuid(), Code = "00000000001", Parent = group.Id };
        var elsewhere = new Nomenclature { Id = Guid.NewGuid(), Code = "00000000002", Parent = Guid.NewGuid(), Version = 1 };

        foreach (var inserting in new[] { true, false })
        {
            group.Version = 1;
            element.Version = 1;
            var error = Assert.Throws<CatalogWriteException>(
                () => InfobaseSession.Prepare(catalog, new[] { group, element, elsewhere }, inserting));

            Assert.Equal([element.Id], error.Refused.Select(refusal => refusal.Id).ToArray());
            Assert.Equal(
                $"The parent '{group.Id}' of the element '{element.Id}' is written in the same set: write it first, then what goes under it.",
                error.Refused[0].Reason);
        }
    }

    [Fact]
    public void Every_refusal_of_a_set_is_named_in_the_order_of_the_set()
    {
        var ownParent = Guid.NewGuid();
        var refused = new[]
        {
            new Nomenclature { Id = Guid.NewGuid(), Code = "123456789012" },
            new Nomenclature { Id = ownParent, Code = "00000000001", Parent = ownParent },
            new Nomenclature { Id = Guid.NewGuid(), Description = "No code" },
        };

        var error = Assert.Throws<CatalogWriteException>(
            () => InfobaseSession.Prepare(Model().GetCatalog<Nomenclature>(), refused, inserting: true));

        Assert.Equal(refused.Select(element => element.Id).ToArray(), error.Refused.Select(refusal => refusal.Id).ToArray());
        Assert.Contains("has at most 11", error.Refused[0].Reason);
        Assert.Contains("cannot be its own parent", error.Refused[1].Reason);
        Assert.Contains("is empty", error.Refused[2].Reason);
        Assert.StartsWith($"Nothing was written to the catalog 'nomenclature': 3 of 3 elements are refused. {error.Refused[0].Reason}", error.Message);
    }

    [Fact]
    public void A_set_of_rows_with_one_id_twice_is_refused_before_the_database_is_touched()
    {
        var id = Guid.NewGuid();

        var error = Assert.Throws<CatalogWriteException>(
            () => InfobaseSession.Prepare(Model().GetCatalog<Country>(), [(id, 0L), (Guid.NewGuid(), 0L), (id, 5L)]));

        Assert.Equal([id, id], error.Refused.Select(refusal => refusal.Id).ToArray());
        Assert.All(error.Refused, refusal => Assert.Null(refusal.Element));
    }

    // Tickets of a nomenclature: owned, with a code and without autonumbering, the catalog of the tests of what a code asks of an element.
    [Catalog("tickets", Owner = typeof(Nomenclature), CodeLength = 5)]
    private sealed class Ticket : CatalogElement
    {
    }
}
