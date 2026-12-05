using Infobase.Catalogs;
using Infobase.Metadata;
using Infobase.Tests.Samples;

namespace Infobase.Tests;

// The numbering apart from the database: what the greatest codes read from it become on the elements of a set.
public sealed class CatalogNumberingTests
{
    private static readonly Guid Owner = Guid.Parse("33333333-3333-3333-3333-333333333333");

    private static readonly Guid Other = Guid.Parse("44444444-4444-4444-4444-444444444444");

    private static CatalogDefinition Catalog<T>()
        where T : CatalogElement =>
        new InfobaseStore(options => options
            .WithConnectionString("Host=localhost")
            .Catalog<Nomenclature>()
            .Catalog<Warehouse>()
            .Catalog<Unit>()
            .Catalog<Project>()
            .Catalog<LongCode>()).Model.GetCatalog<T>();

    [Fact]
    public void The_first_element_of_a_series_is_numbered_one_and_the_next_one_after_the_greatest_stored()
    {
        var catalog = Catalog<Warehouse>();
        var first = new Warehouse { Id = Guid.NewGuid() };
        var next = new Warehouse { Id = Guid.NewGuid() };

        InfobaseSession.Number(catalog, [first], Greatest((null, "", null)));
        InfobaseSession.Number(catalog, [next], Greatest((null, "", "000040")));

        Assert.Equal("000001", first.Code);
        Assert.Equal("000041", next.Code);
    }

    [Fact]
    public void A_prefix_is_followed_by_the_number_in_all_the_digits_the_code_has_left()
    {
        var element = new Warehouse { Id = Guid.NewGuid(), CodePrefix = "AB" };

        // The number under a prefix is read under that prefix alone: another prefix of the catalog is another numbering.
        InfobaseSession.Number(Catalog<Warehouse>(), [element], Greatest((null, "CD", "009999"), (null, "AB", "AB0017")));

        Assert.Equal("AB0018", element.Code);
    }

    [Fact]
    public void A_set_is_numbered_in_its_order_within_each_series_and_prefix()
    {
        var first = new Unit { Id = Guid.NewGuid(), Owner = Owner };
        var elsewhere = new Unit { Id = Guid.NewGuid(), Owner = Other };
        var second = new Unit { Id = Guid.NewGuid(), Owner = Owner };

        InfobaseSession.Number(Catalog<Unit>(), [first, elsewhere, second], Greatest((Owner, "", "00010")));

        // The first and the second are of one owner: the unit of another owner is another series, numbered from one.
        Assert.Equal("00011", first.Code);
        Assert.Equal("00001", elsewhere.Code);
        Assert.Equal("00012", second.Code);
    }

    [Fact]
    public void The_numbering_goes_past_a_code_given_by_hand_in_the_same_set()
    {
        var given = new Unit { Id = Guid.NewGuid(), Owner = Owner, Code = "00050" };
        var unpadded = new Unit { Id = Guid.NewGuid(), Owner = Owner, Code = "51" };
        var numbered = new Unit { Id = Guid.NewGuid(), Owner = Owner };

        InfobaseSession.Number(Catalog<Unit>(), [given, unpadded, numbered], Greatest((Owner, "", null)));

        // A code of another form, like the unpadded one, is no number to go past: it can never equal a code of the form the library gives.
        Assert.Equal("00051", numbered.Code);

        // The code given by hand counts wherever it stands in the set: a code the library gives can never equal one given by hand in the same set.
        var before = new Unit { Id = Guid.NewGuid(), Owner = Owner };
        var after = new Unit { Id = Guid.NewGuid(), Owner = Owner };
        InfobaseSession.Number(Catalog<Unit>(), [before, given, after], Greatest((Owner, "", null)));

        Assert.Equal("00051", before.Code);
        Assert.Equal("00052", after.Code);
    }

    [Fact]
    public void A_prefix_inside_the_room_of_another_numbers_past_what_that_one_gave()
    {
        var plain = new Warehouse { Id = Guid.NewGuid() };
        var prefixed = new Warehouse { Id = Guid.NewGuid(), CodePrefix = "25" };

        // The stored "250001" is the number 250001 without a prefix and 001 under "25": the room of "25" lies inside the room of no prefix.
        InfobaseSession.Number(Catalog<Warehouse>(), [plain, prefixed], Greatest((null, "", "250001"), (null, "25", "250001")));

        // A code given under the shorter prefix is of the form under the longer one: the numbering there goes past it.
        Assert.Equal("250002", plain.Code);
        Assert.Equal("250003", prefixed.Code);

        // The other way round.
        var other = new Warehouse { Id = Guid.NewGuid(), CodePrefix = "25" };
        var later = new Warehouse { Id = Guid.NewGuid() };

        InfobaseSession.Number(Catalog<Warehouse>(), [other, later], Greatest((null, "", "250001"), (null, "25", "250001")));

        Assert.Equal("250002", other.Code);
        Assert.Equal("250003", later.Code);

        // Interleaved: each goes past what the ones before it were given, under either prefix.
        Warehouse[] set =
        [
            new() { Id = Guid.NewGuid() },
            new() { Id = Guid.NewGuid(), CodePrefix = "25" },
            new() { Id = Guid.NewGuid(), CodePrefix = "25" },
            new() { Id = Guid.NewGuid() },
        ];

        InfobaseSession.Number(Catalog<Warehouse>(), set, Greatest((null, "", "250001"), (null, "25", "250001")));

        Assert.Equal(["250002", "250003", "250004", "250005"], set.Select(element => element.Code).ToArray());
    }

    [Fact]
    public void A_greatest_code_of_another_form_is_as_nothing_stored()
    {
        var element = new Unit { Id = Guid.NewGuid(), Owner = Owner };

        InfobaseSession.Number(Catalog<Unit>(), [element], Greatest((Owner, "", "9")));

        Assert.Equal("00001", element.Code);
    }

    [Fact]
    public void An_element_whose_number_would_not_fit_is_refused()
    {
        var id = Guid.NewGuid();
        var element = new Unit { Id = id, Owner = Owner, CodePrefix = "0000" };

        // One digit is left after the prefix, and its nine numbers are taken up to the last.
        var error = Assert.Throws<InvalidOperationException>(
            () => InfobaseSession.Number(Catalog<Unit>(), [element], Greatest((Owner, "0000", "00009"))));

        Assert.Equal($"The element '{id}' cannot be numbered among the elements of the owner '{Owner}' in the catalog 'units': every number of 1 digit after the prefix '0000' is taken.", error.Message);
        Assert.Null(element.Code);

        var whole = new Warehouse { Id = Guid.NewGuid() };
        Assert.Equal($"The element '{whole.Id}' cannot be numbered in the catalog 'warehouses': every number of 6 digits is taken.",
            Assert.Throws<InvalidOperationException>(
                () => InfobaseSession.Number(Catalog<Warehouse>(), [whole], Greatest((null, "", "999999")))).Message);
    }

    [Fact]
    public void In_a_set_an_element_that_cannot_be_numbered_refuses_the_set_and_is_named()
    {
        var fitting = new Unit { Id = Guid.NewGuid(), Owner = Other, CodePrefix = "0000" };
        var exhausted = new Unit { Id = Guid.NewGuid(), Owner = Owner, CodePrefix = "0000" };

        var error = Assert.Throws<CatalogWriteException>(
            () => InfobaseSession.Number(Catalog<Unit>(), [fitting, exhausted], Greatest((Owner, "0000", "00009"), (Other, "0000", "00007"))));

        Assert.Equal([exhausted.Id], error.Refused.Select(refusal => refusal.Id).ToArray());
        Assert.Same(exhausted, error.Refused[0].Element);
        Assert.Contains("cannot be numbered among the elements of the owner '" + Owner + "'", error.Refused[0].Reason);
        Assert.Null(exhausted.Code);

        // The other element got its code before the set was refused: the write of the set stands on every element passing.
        Assert.Equal("00008", fitting.Code);
    }

    [Fact]
    public void The_root_of_a_hierarchy_and_every_parent_are_series_apart()
    {
        var parent = Guid.NewGuid();
        var atRoot = new Project { Id = Guid.NewGuid() };
        var under = new Project { Id = Guid.NewGuid(), Parent = parent };

        InfobaseSession.Number(Catalog<Project>(), [atRoot, under], Greatest((null, "", "000009"), (parent, "", "000123")));

        Assert.Equal("000010", atRoot.Code);
        Assert.Equal("000124", under.Code);
    }

    [Fact]
    public void A_number_longer_than_an_integer_type_is_numbered_all_the_same()
    {
        var element = new LongCode { Id = Guid.NewGuid() };

        // Twenty-five digits: more than a long or a decimal holds exactly.
        InfobaseSession.Number(Catalog<LongCode>(), [element], Greatest((null, "", "1234567890123456789012344")));

        Assert.Equal("1234567890123456789012345", element.Code);
    }

    // The greatest code stored per series and prefix, as the write reads it from the database.
    private static Dictionary<(Guid? Series, string Prefix), string?> Greatest(params (Guid? Series, string Prefix, string? Code)[] rows) =>
        rows.ToDictionary(row => (row.Series, row.Prefix), row => row.Code);

    [Catalog("long_codes", CodeLength = 25, Autonumbering = true)]
    private sealed class LongCode : CatalogElement
    {
    }
}
