using Infobase.IntegrationTests.Support;
using Infobase.Tests.Samples;
using Xunit;

namespace Infobase.IntegrationTests;

// The example of the catalogs of the README, step for step as it stands there. A change of the
// library changes the example, and this test is what tells when it does: the group without a code,
// the update before the mark and the delete from the leaves each became what they are once.
[Collection(PostgresFixture.CollectionName)]
public sealed class ReadmeExampleTests(PostgresFixture fixture)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_example_of_the_catalogs_in_the_readme_runs_as_it_is_written()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore();
        await using var session = await store.OpenSessionAsync(Ct);
        var token = Code();

        // A group needs no code in a catalog with a code; an element needs one.
        var lenses = new Nomenclature { Description = "Lenses " + token, IsGroup = true };
        await session.InsertAsync(lenses, Ct);
        var lens = new Nomenclature { Code = token, Description = "Lens 50mm", Parent = lenses.Id };
        await session.InsertAsync(lens, Ct);
        await session.InsertAsync(new Unit { Code = "00001", Description = "pcs", Owner = lens.Id, Factor = 1m }, Ct);

        // Read by code within its owner, as children of a group, as the whole tree, or by a condition.
        var pcs = await session.FindByCodeAsync<Unit>("00001", owner: lens.Id, cancellationToken: Ct);
        var children = await session.SelectByParentAsync<Nomenclature>(lenses.Id, cancellationToken: Ct);
        var tree = await session.SelectInHierarchyAsync<Nomenclature>(lenses.Id, x => !x.IsGroup, cancellationToken: Ct);
        var services = await session.SelectAsync<Nomenclature>(x => x.Service, cancellationToken: Ct);

        // The same readers answer a page: at most 20 rows from the 40th, in the order of the catalog.
        var page = await session.SelectAsync<Nomenclature>(offset: 40, limit: 20, cancellationToken: Ct);

        // An update writes only while the row is of the version the element carries: the insert set it.
        lens.Description = "Lens 50mm f/1.8";
        await session.UpdateAsync(lens, Ct);

        // Mark, then delete from the leaves: the mark reaches everything under the group,
        // and a delete takes only what has nothing under it, with what the element owned.
        await session.SetDeletionMarkAsync<Nomenclature>(lenses.Id, cancellationToken: Ct);
        await session.DeleteAsync<Nomenclature>(lens.Id, cancellationToken: Ct);
        await session.DeleteAsync<Nomenclature>(lenses.Id, cancellationToken: Ct);

        Assert.NotEqual(Guid.Empty, lenses.Id);
        Assert.NotEqual(0L, lens.Version);
        Assert.NotNull(pcs);
        Assert.Equal([lens.Id], children.Select(element => element.Id));
        Assert.Equal([lens.Id], tree.Select(element => element.Id));
        Assert.Empty(services);
        Assert.InRange(page.Count, 0, 20);
        Assert.Null(await session.GetAsync<Nomenclature>(lens.Id, Ct));
        Assert.Null(await session.GetAsync<Unit>(pcs!.Id, Ct));
        Assert.Null(await session.GetAsync<Nomenclature>(lenses.Id, Ct));
    }

    // A code of the 11 characters the catalog takes, unlike any of another run.
    private static string Code() => Guid.NewGuid().ToString("N")[..11].ToUpperInvariant();
}
