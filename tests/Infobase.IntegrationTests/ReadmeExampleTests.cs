using Infobase.IntegrationTests.Support;
using Infobase.Registers;
using Infobase.Tests.Samples;
using Xunit;

namespace Infobase.IntegrationTests;

// The example of the catalogs of the README, step for step as it stands there, with the reference
// of its register. A change of the library changes the example, and this test is what tells when
// it does: the group without a code, the update before the mark and the delete from the leaves each
// became what they are once.
// Every test shares its tables with the others and with the earlier runs: what the example reads of
// a whole catalog is asserted on the elements this test wrote alone, whatever another test or an
// earlier run left in it.
[Collection(PostgresFixture.CollectionName)]
public sealed class ReadmeExampleTests(PostgresFixture fixture)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_example_of_the_catalogs_in_the_readme_runs_as_it_is_written()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore(checkReferences: true);
        await using var session = await store.OpenSessionAsync(Ct);
        var token = Code();

        // A group needs no code in a catalog with a code; an element needs one.
        var lenses = new Nomenclature { Description = "Lenses " + token, IsGroup = true };
        await session.InsertAsync(lenses, Ct);
        var lens = new Nomenclature { Code = token, Description = "Lens 50mm", Parent = lenses.Id };
        await session.InsertAsync(lens, Ct);
        await session.InsertAsync(new Unit { Code = "00001", Description = "pcs", Owner = lens.Id, Factor = 1m }, Ct);

        // Written without a code, a unit gets the next one of its owner, after the greatest code stored there.
        var box = new Unit { Description = "Box", Owner = lens.Id, Factor = 10m };
        await session.InsertAsync(box, Ct);

        // A reference is checked on a write where the store checks references: this one names a stored element.
        // One that names no stored element is refused, and nothing is written.
        var day = store.Local(2026, 3, 15);
        await session.WriteAsync(new RegisterSet<Discount> { Records = { new Discount { Period = day, Nomenclature = lens, Percent = 10m } } }, Ct);
        var missing = Guid.NewGuid();
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => session.WriteAsync(new RegisterSet<Discount> { Records = { new Discount { Period = day, Nomenclature = missing, Percent = 5m } } }, Ct));

        // What refers to an element: every register and catalog that holds its id in a reference, and how many rows.
        var uses = await session.UsedByAsync<Nomenclature>(lens.Id, Ct);
        var rejected = await session.RecordsAsync<Discount>(x => x.Nomenclature == missing, cancellationToken: Ct);

        // A set of elements goes in one statement, as a whole: one refused element refuses the set,
        // and CatalogWriteException names each of them with its reason. A parent is stored first.
        var filters = new Nomenclature { Description = "Filters " + token, IsGroup = true };
        await session.InsertAsync(filters, Ct);
        var uv = new Nomenclature { Code = Code(), Description = "UV filter", Parent = filters.Id };
        var polarizer = new Nomenclature { Code = Code(), Description = "Polarizer", Parent = filters.Id };
        await session.InsertManyAsync(new[] { uv, polarizer }, Ct);

        // Read by code within its owner, as children of a group, as the whole tree, or by a condition.
        var pcs = await session.FindByCodeAsync<Unit>("00001", owner: lens.Id, cancellationToken: Ct);
        var children = await session.SelectByParentAsync<Nomenclature>(lenses.Id, cancellationToken: Ct);
        var tree = await session.SelectInHierarchyAsync<Nomenclature>(lenses.Id, x => !x.IsGroup, cancellationToken: Ct);
        var services = await session.SelectAsync<Nomenclature>(x => x.Service, cancellationToken: Ct);

        // The same readers answer a page: at most 20 rows from the 40th, in the order of the catalog.
        var page = await session.SelectAsync<Nomenclature>(offset: 40, limit: 20, cancellationToken: Ct);

        // A query composes the parts of a reader, call by call: conditions, an order and a page. Nothing is filtered by default.
        var sorted = await session.Query<Unit>().Where(x => x.Owner == lens.Id).OrderByDescending(x => x.Code).Page(limit: 20).ToListAsync(Ct);
        var units = await session.Query<Unit>().Where(x => x.Owner == lens.Id).CountAsync(Ct);

        // An update writes only while the row is of the version the element carries: the insert set it.
        lens.Description = "Lens 50mm f/1.8";
        await session.UpdateAsync(lens, Ct);

        // A group moves under another one in one call, with everything under it: only the group is written.
        await session.MoveAsync<Nomenclature>(filters.Id, lenses.Id, filters.Version, cancellationToken: Ct);
        Assert.Equal(lenses.Id, (await session.GetAsync<Nomenclature>(filters.Id, Ct))!.Parent);

        // A set is updated and deleted the same way, as a whole.
        uv.Description = "UV filter 62mm";
        polarizer.Description = "Polarizer 72mm";
        await session.UpdateManyAsync(new[] { uv, polarizer }, Ct);
        Assert.Equal("UV filter 62mm", (await session.GetAsync<Nomenclature>(uv.Id, Ct))!.Description);
        await session.DeleteManyAsync<Nomenclature>(new[] { (uv.Id, uv.Version), (polarizer.Id, polarizer.Version) }, Ct);
        await session.DeleteAsync<Nomenclature>(filters.Id, cancellationToken: Ct);

        // Mark, then delete from the leaves: the mark reaches everything under the group,
        // and a delete takes only what has nothing under it, with what the element owned.
        await session.SetDeletionMarkAsync<Nomenclature>(lenses.Id, cancellationToken: Ct);
        await session.DeleteAsync<Nomenclature>(lens.Id, cancellationToken: Ct);
        await session.DeleteAsync<Nomenclature>(lenses.Id, cancellationToken: Ct);

        // A catalog declares predefined elements in its class: EnsureCreatedAsync wrote them where they were absent, and one is read by name.
        var dollar = await session.GetPredefinedAsync<Currency>(nameof(Currency.Usd), Ct);

        Assert.Equal("USD", dollar!.Code);
        Assert.Equal("Usd", dollar.Predefined);
        Assert.NotEqual(Guid.Empty, lenses.Id);
        Assert.NotEqual(0L, lens.Version);
        Assert.NotNull(pcs);
        Assert.Equal("00002", box.Code);
        Assert.Equal([("discounts", "Nomenclature", 1L)], uses.Select(use => (use.Name, use.Field, use.Count)).ToArray());
        Assert.Empty(rejected);
        Assert.Equal([lens.Id], children.Select(element => element.Id));
        Assert.Equal([lens.Id], tree.Select(element => element.Id));
        Assert.DoesNotContain(services, element => element.Id == lenses.Id || element.Id == lens.Id || element.Id == filters.Id || element.Id == uv.Id || element.Id == polarizer.Id);
        Assert.InRange(page.Count, 0, 20);
        Assert.Equal([box.Id, pcs!.Id], sorted.Select(unit => unit.Id).ToArray());
        Assert.Equal(2L, units);
        Assert.Null(await session.GetAsync<Nomenclature>(uv.Id, Ct));
        Assert.Null(await session.GetAsync<Nomenclature>(filters.Id, Ct));
        Assert.Null(await session.GetAsync<Nomenclature>(lens.Id, Ct));
        Assert.Null(await session.GetAsync<Unit>(pcs!.Id, Ct));
        Assert.Null(await session.GetAsync<Unit>(box.Id, Ct));
        Assert.Null(await session.GetAsync<Nomenclature>(lenses.Id, Ct));
    }

    // A code of the 11 characters the catalog takes, unlike any of another run.
    private static string Code() => Guid.NewGuid().ToString("N")[..11].ToUpperInvariant();
}
