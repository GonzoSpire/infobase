using Infobase.Catalogs;
using Infobase.Metadata;
using Infobase.Tests.Samples;

namespace Infobase.Tests;

// The predefined elements a write has to write, as Absent finds them from the declarations of the class and from what is stored.
public sealed class CatalogPredefinedTests
{
    private static InfobaseModel Model() => new InfobaseStore(options => options
        .WithConnectionString("Host=localhost")
        .Catalog<Currency>()
        .Catalog<Category>()
        .Catalog<Vehicle>()
        .Catalog<Wheel>()
        .Catalog<Levels>()
        .Catalog<WithId>()).Model;

    private static Dictionary<string, Guid> None() => new();

    [Fact]
    public void Every_declaration_is_absent_on_an_empty_table()
    {
        var catalog = Model().GetCatalog<Currency>();

        var levels = InfobaseSession.Absent(catalog, None(), None());

        var level = Assert.Single(levels);
        Assert.Equal(["Usd", "Eur"], level.Select(entry => entry.Name));
        Assert.Equal(["USD", "EUR"], level.Select(entry => entry.Element.Code));
        Assert.All(level, entry => Assert.NotEqual(Guid.Empty, entry.Element.Id));
        Assert.NotEqual(level[0].Element.Id, level[1].Element.Id);
    }

    [Fact]
    public void A_predefined_element_that_is_stored_is_left_as_it_is()
    {
        var catalog = Model().GetCatalog<Currency>();
        var stored = new Dictionary<string, Guid> { ["Usd"] = Guid.NewGuid() };

        var level = Assert.Single(InfobaseSession.Absent(catalog, stored, None()));

        Assert.Equal("Eur", Assert.Single(level).Name);
    }

    [Fact]
    public void An_id_given_by_a_declaration_is_kept_and_one_that_is_not_is_new_in_every_write()
    {
        var catalog = Model().GetCatalog<WithId>();

        var first = Assert.Single(InfobaseSession.Absent(catalog, None(), None()));
        var second = Assert.Single(InfobaseSession.Absent(catalog, None(), None()));

        var fixedFirst = Assert.Single(first, entry => entry.Name == "Fixed");
        var fixedSecond = Assert.Single(second, entry => entry.Name == "Fixed");
        Assert.Equal(WithId.Given, fixedFirst.Element.Id);
        Assert.Equal(WithId.Given, fixedSecond.Element.Id);

        // Every tenant writes its own elements: an id the declaration does not give is new in every write.
        var freshFirst = Assert.Single(first, entry => entry.Name == "Fresh");
        var freshSecond = Assert.Single(second, entry => entry.Name == "Fresh");
        Assert.NotEqual(freshFirst.Element.Id, freshSecond.Element.Id);
    }

    [Fact]
    public void A_parent_given_by_a_name_is_the_id_of_its_element_when_nothing_is_stored()
    {
        var catalog = Model().GetCatalog<Category>();

        var levels = InfobaseSession.Absent(catalog, None(), None());

        // A parent is stored before what goes under it: the group is one level, the element under it the next.
        var office = Assert.Single(levels[0]);
        var paper = Assert.Single(levels[1]);
        Assert.Equal("Office", office.Name);
        Assert.Equal("Paper", paper.Name);
        Assert.Equal(office.Element.Id, paper.Element.Parent);
    }

    [Fact]
    public void A_parent_given_by_a_name_is_the_id_of_the_stored_element()
    {
        var catalog = Model().GetCatalog<Category>();
        var storedOffice = Guid.NewGuid();

        var levels = InfobaseSession.Absent(catalog, new Dictionary<string, Guid> { ["Office"] = storedOffice }, None());

        // The parent is stored, so nothing keeps the element waiting for a level under it.
        var paper = Assert.Single(Assert.Single(levels));
        Assert.Equal("Paper", paper.Name);
        Assert.Equal(storedOffice, paper.Element.Parent);
    }

    [Fact]
    public void A_deep_hierarchy_is_written_level_by_level_from_the_top()
    {
        var catalog = Model().GetCatalog<Levels>();

        var levels = InfobaseSession.Absent(catalog, None(), None());

        Assert.Equal(["Top", "Other"], levels[0].Select(entry => entry.Name));
        Assert.Equal(["Middle"], levels[1].Select(entry => entry.Name));
        Assert.Equal(["Bottom"], levels[2].Select(entry => entry.Name));

        var top = levels[0].Single(entry => entry.Name == "Top");
        var middle = Assert.Single(levels[1]);
        var bottom = Assert.Single(levels[2]);
        Assert.Equal(top.Element.Id, middle.Element.Parent);
        Assert.Equal(middle.Element.Id, bottom.Element.Parent);
    }

    [Fact]
    public void An_owner_given_by_a_name_is_the_id_of_the_predefined_element_of_the_owner()
    {
        var catalog = Model().GetCatalog<Wheel>();
        var truck = Guid.NewGuid();

        var level = Assert.Single(InfobaseSession.Absent(catalog, None(), new Dictionary<string, Guid> { ["Truck"] = truck }));

        var front = Assert.Single(level);
        Assert.Equal("Front", front.Name);
        Assert.Equal(truck, front.Element.Owner);
    }

    [Fact]
    public void An_owner_given_by_a_name_that_is_not_stored_is_refused()
    {
        var catalog = Model().GetCatalog<Wheel>();

        var error = Assert.Throws<InvalidOperationException>(() => InfobaseSession.Absent(catalog, None(), None()));

        Assert.Equal(
            "The predefined element 'Front' of the catalog 'wheels' has the owner 'Truck', which is not stored: "
            + "write the predefined elements of the catalog 'vehicles' first.",
            error.Message);
    }

    [Fact]
    public void A_declaration_is_copied_with_its_requisites_and_is_never_the_element_written()
    {
        var catalog = Model().GetCatalog<Vehicle>();

        var truck = Assert.Single(Assert.Single(InfobaseSession.Absent(catalog, None(), None())));

        // The declaration is kept by the model, without an id: the write copies it, requisites included, and gives the copy its id.
        Assert.NotSame(Vehicle.Truck, truck.Element);
        Assert.Equal(typeof(Vehicle), truck.Element.GetType());
        Assert.Equal("TRUCK", truck.Element.Code);
        Assert.Equal(3, ((Vehicle)truck.Element).Axes);
        Assert.Equal(Guid.Empty, Vehicle.Truck.Id);
        Assert.NotEqual(Guid.Empty, truck.Element.Id);
    }

    // Three levels of predefined elements, declared out of order: the walk puts a parent in a level before what is under it.
    [Catalog("levels", Hierarchy = CatalogHierarchy.Elements)]
    private sealed class Levels : CatalogElement
    {
        [Predefined(Parent = nameof(Middle))]
        public static Levels Bottom => new() { Description = "Bottom" };

        [Predefined]
        public static Levels Top => new() { Description = "Top" };

        [Predefined(Parent = nameof(Top))]
        public static Levels Middle => new() { Description = "Middle" };

        [Predefined]
        public static Levels Other => new() { Description = "Other" };
    }

    [Catalog("with_id")]
    private sealed class WithId : CatalogElement
    {
        private static readonly Guid _given = Guid.NewGuid();

        [Predefined]
        public static WithId Fixed => new() { Id = _given };

        [Predefined]
        public static WithId Fresh => new();

        public static Guid Given => _given;
    }
}
