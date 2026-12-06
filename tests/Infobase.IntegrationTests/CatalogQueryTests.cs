using Infobase.Catalogs;
using Infobase.IntegrationTests.Support;
using Infobase.Tests.Samples;
using Xunit;

namespace Infobase.IntegrationTests;

// Every test shares its tables with the others and with the earlier runs: a query of a test
// narrows its rows to the elements the test created, by their ids.
[Collection(PostgresFixture.CollectionName)]
public sealed class CatalogQueryTests(PostgresFixture fixture)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_query_answers_in_the_order_of_its_keys_and_the_id_ends_every_tie()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore();
        await using var session = await store.OpenSessionAsync(Ct);
        var (alpha, beta, zeta, delta, gamma, _) = await FiveAsync(session);
        var ids = new[] { alpha.Id, beta.Id, zeta.Id, delta.Id, gamma.Id };
        var mine = session.Query<Partner>().Where(x => ids.Contains(x.Id));

        Assert.Equal([alpha.Id, beta.Id, zeta.Id, delta.Id, gamma.Id], await IdsAsync(mine.OrderBy(x => x.Lead)));

        // The id ends the order ascending, whatever the way of the key: it is the key of the ties, from the smallest.
        Assert.Equal([delta.Id, gamma.Id, alpha.Id, beta.Id, zeta.Id], await IdsAsync(mine.OrderByDescending(x => x.Lead)));
        Assert.Equal([beta.Id, alpha.Id, zeta.Id, gamma.Id, delta.Id], await IdsAsync(mine.OrderBy(x => x.Lead).ThenByDescending(x => x.Code)));
        Assert.Equal([zeta.Id, alpha.Id, beta.Id, delta.Id, gamma.Id], await IdsAsync(mine.OrderBy(x => x.Code)));
        Assert.Equal([gamma.Id, delta.Id, beta.Id, alpha.Id, zeta.Id], await IdsAsync(mine.OrderByDescending(x => x.Code)));
        Assert.Equal([alpha.Id, beta.Id, delta.Id, gamma.Id, zeta.Id], await IdsAsync(mine.OrderBy(x => x.Description)));

        // Every element answered carries the version of its row.
        Assert.NotEqual(0L, (await mine.OrderBy(x => x.Lead).FirstAsync(Ct))!.Version);
    }

    [Fact]
    public async Task A_null_in_a_key_of_an_order_comes_last_ascending_and_first_descending()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore();
        await using var session = await store.OpenSessionAsync(Ct);
        var prefix = Code();
        var pickup = new Offer { Code = prefix + "1", Kind = OfferKind.Goods, Delivery = DeliveryWay.Pickup };
        var courier = new Offer { Code = prefix + "2", Kind = OfferKind.Work, Delivery = DeliveryWay.Courier };
        var none = new Offer { Code = prefix + "3", Kind = OfferKind.Service };
        await session.InsertManyAsync([none, courier, pickup], Ct);
        var ids = new[] { pickup.Id, courier.Id, none.Id };
        var mine = session.Query<Offer>().Where(x => ids.Contains(x.Id));

        // A null is no value to compare: PostgreSQL puts it last from the smallest and first from the greatest.
        Assert.Equal([pickup.Id, courier.Id, none.Id], await IdsAsync(mine.OrderBy(x => x.Delivery)));
        Assert.Equal([none.Id, courier.Id, pickup.Id], await IdsAsync(mine.OrderByDescending(x => x.Delivery)));
    }

    [Fact]
    public async Task Without_a_key_a_query_answers_in_the_order_of_the_catalog()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore();
        await using var session = await store.OpenSessionAsync(Ct);
        var (alpha, beta, zeta, delta, gamma, _) = await FiveAsync(session);
        var ids = new[] { alpha.Id, beta.Id, zeta.Id, delta.Id, gamma.Id };

        // By the code, as the reader answers: the statement of a query without a key is the statement of the reader.
        Assert.Equal([zeta.Id, alpha.Id, beta.Id, delta.Id, gamma.Id], await IdsAsync(session.Query<Partner>().Where(x => ids.Contains(x.Id))));
        Assert.Equal(
            await IdsAsync(session.Query<Partner>().Where(x => ids.Contains(x.Id))),
            (await session.SelectAsync<Partner>(x => ids.Contains(x.Id), cancellationToken: Ct)).Select(element => element.Id).ToArray());

        // A catalog without a code is ordered by its description.
        var countries = new[] { new Country { Description = "Zeta" }, new Country { Description = "Alpha" }, new Country { Description = "Beta" } };
        await session.InsertManyAsync(countries, Ct);
        var countryIds = countries.Select(country => country.Id).ToArray();

        Assert.Equal([countries[1].Id, countries[2].Id, countries[0].Id], await IdsAsync(session.Query<Country>().Where(x => countryIds.Contains(x.Id))));
    }

    [Fact]
    public async Task Every_condition_of_a_query_has_to_be_met()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore();
        await using var session = await store.OpenSessionAsync(Ct);
        var (alpha, beta, zeta, delta, gamma, first) = await FiveAsync(session);
        var ids = new[] { alpha.Id, beta.Id, zeta.Id, delta.Id, gamma.Id };
        var mine = session.Query<Partner>().Where(x => ids.Contains(x.Id));

        // The conditions are joined by AND, each call adding one; without a key the rows come in the order of the catalog, by the code.
        Assert.Equal([zeta.Id, alpha.Id, beta.Id], await IdsAsync(mine.Where(x => x.Lead == first)));
        Assert.Equal([alpha.Id], await IdsAsync(mine.Where(x => x.Lead == first).Where(x => x.Description != "Beta").Where(x => x.Description != "Zeta")));
    }

    [Fact]
    public async Task A_page_of_a_query_is_cut_from_its_rows_in_the_order_of_the_query()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore();
        await using var session = await store.OpenSessionAsync(Ct);
        var (alpha, beta, zeta, delta, gamma, first) = await FiveAsync(session);
        var ids = new[] { alpha.Id, beta.Id, zeta.Id, delta.Id, gamma.Id };
        var mine = session.Query<Partner>().Where(x => ids.Contains(x.Id)).OrderBy(x => x.Code);

        Assert.Equal([zeta.Id, alpha.Id], await IdsAsync(mine.Page(limit: 2)));
        Assert.Equal([beta.Id, delta.Id], await IdsAsync(mine.Page(offset: 2, limit: 2)));
        Assert.Equal([gamma.Id], await IdsAsync(mine.Page(offset: 4, limit: 2)));

        // Past the last row a page is empty, and so is one that asks for no rows; without a limit the rows go on to the end.
        Assert.Empty(await mine.Page(offset: 5, limit: 2).ToListAsync(Ct));
        Assert.Empty(await mine.Page(limit: 0).ToListAsync(Ct));
        Assert.Equal([beta.Id, delta.Id, gamma.Id], await IdsAsync(mine.Page(offset: 2)));

        // The offset counts the rows the conditions match.
        Assert.Equal([beta.Id], await IdsAsync(mine.Where(x => x.Lead == first).Page(offset: 2)));
    }

    [Fact]
    public async Task A_query_counts_the_elements_its_conditions_match_whatever_its_keys_and_its_page()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore();
        await using var session = await store.OpenSessionAsync(Ct);
        var (alpha, beta, zeta, delta, gamma, first) = await FiveAsync(session);
        var ids = new[] { alpha.Id, beta.Id, zeta.Id, delta.Id, gamma.Id };
        var mine = session.Query<Partner>().Where(x => ids.Contains(x.Id));

        Assert.Equal(5L, await mine.CountAsync(Ct));
        Assert.Equal(3L, await mine.Where(x => x.Lead == first).CountAsync(Ct));
        Assert.Equal(0L, await mine.Where(x => x.Lead == Guid.NewGuid()).CountAsync(Ct));

        // The keys and the page do not reach the count: a page and its total are asked of one query.
        Assert.Equal(5L, await mine.OrderByDescending(x => x.Code).Page(offset: 1, limit: 2).CountAsync(Ct));
    }

    [Fact]
    public async Task The_first_element_of_a_query_is_the_first_of_its_rows_and_null_when_there_are_none()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore();
        await using var session = await store.OpenSessionAsync(Ct);
        var (alpha, beta, zeta, delta, gamma, _) = await FiveAsync(session);
        var ids = new[] { alpha.Id, beta.Id, zeta.Id, delta.Id, gamma.Id };
        var mine = session.Query<Partner>().Where(x => ids.Contains(x.Id));

        Assert.Equal(zeta.Id, (await mine.OrderBy(x => x.Code).FirstAsync(Ct))!.Id);
        Assert.Equal(gamma.Id, (await mine.OrderByDescending(x => x.Code).FirstAsync(Ct))!.Id);

        // The page of the query is cut to one row, from its offset.
        Assert.Equal(beta.Id, (await mine.OrderBy(x => x.Code).Page(offset: 2).FirstAsync(Ct))!.Id);
        Assert.Null(await mine.Where(x => x.Lead == Guid.NewGuid()).FirstAsync(Ct));
    }

    [Fact]
    public async Task The_children_of_a_parent_are_a_condition_of_a_query()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore();
        await using var session = await store.OpenSessionAsync(Ct);
        var group = new Nomenclature { Code = Code(11), Description = "Lenses", IsGroup = true };
        await session.InsertAsync(group, Ct);
        var prefix = Code(10);
        var lens = new Nomenclature { Code = prefix + "2", Description = "Lens 50mm", Parent = group.Id };
        var filter = new Nomenclature { Code = prefix + "1", Description = "UV filter", Parent = group.Id };
        await session.InsertManyAsync([lens, filter], Ct);

        // A query reads the whole catalog: the parent is a condition of it, and the reader of a parent answers the same rows.
        var children = session.Query<Nomenclature>().Where(x => x.Parent == group.Id);

        Assert.Equal([filter.Id, lens.Id], await IdsAsync(children.OrderBy(x => x.Code)));
        Assert.Equal([filter.Id, lens.Id], await IdsAsync(children));
        Assert.Equal(
            [filter.Id, lens.Id],
            (await session.SelectByParentAsync<Nomenclature>(group.Id, cancellationToken: Ct)).Select(element => element.Id).ToArray());
    }

    // Five partners whose keys are ordered each its own way. Three share a lead and tie on it, and they
    // are written from the greatest id: the id ends the tie, not the write. The ids are made with a
    // first byte of their place, as PostgreSQL orders uuids by their bytes.
    private static async Task<(Partner Alpha, Partner Beta, Partner Zeta, Partner Delta, Partner Gamma, Guid First)> FiveAsync(
        InfobaseSession session)
    {
        var prefix = Code();
        var first = new Guid(1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0);
        var second = new Guid(2, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0);
        var alpha = new Partner { Id = Placed(1), Code = prefix + "2", Description = "Alpha", Lead = first };
        var beta = new Partner { Id = Placed(2), Code = prefix + "3", Description = "Beta", Lead = first };
        var zeta = new Partner { Id = Placed(3), Code = prefix + "1", Description = "Zeta", Lead = first };
        var delta = new Partner { Id = Placed(4), Code = prefix + "4", Description = "Delta", Lead = second };
        var gamma = new Partner { Id = Placed(5), Code = prefix + "5", Description = "Gamma", Lead = second };
        await session.InsertManyAsync([zeta, alpha, beta, gamma, delta], Ct);
        return (alpha, beta, zeta, delta, gamma, first);
    }

    private static Guid Placed(byte place) =>
        new(place << 24 | Random.Shared.Next(1 << 24), (short)Random.Shared.Next(short.MaxValue + 1), (short)Random.Shared.Next(short.MaxValue + 1), new byte[8]);

    private static async Task<Guid[]> IdsAsync<T>(InfobaseQuery<T> query) where T : CatalogElement =>
        (await query.ToListAsync(Ct)).Select(element => element.Id).ToArray();

    // A code of the 8 characters before the digit the test adds: the catalog takes 9, unlike any of another run.
    private static string Code() => Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();

    // A code of the length the catalog takes, unlike any of another run.
    private static string Code(int length) => Guid.NewGuid().ToString("N").Substring(0, length);
}
