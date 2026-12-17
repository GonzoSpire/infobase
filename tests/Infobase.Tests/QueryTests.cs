using Infobase.Tests.Samples;
using Npgsql;

namespace Infobase.Tests;

public sealed class QueryTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly Guid Owner = Guid.Parse("33333333-3333-3333-3333-333333333333");

    [Fact]
    public async Task A_query_is_ordered_once_and_a_key_after_the_first_needs_the_first()
    {
        using var store = CreateStore();
        // The connection is never opened: a query that reached the database would fail another way.
        await using var session = new InfobaseSession(new NpgsqlConnection("Host=localhost"), store);

        var ordered = session.Query<Partner>().OrderBy(x => x.Code);

        Assert.Equal(
            "The query over the catalog 'partners' is ordered already: a key after the first goes by ThenBy or ThenByDescending.",
            Assert.Throws<InvalidOperationException>(() => ordered.OrderByDescending(x => x.Description)).Message);
        Assert.Equal(
            "The query over the catalog 'partners' has no first key: ThenBy and ThenByDescending come after OrderBy or OrderByDescending.",
            Assert.Throws<InvalidOperationException>(() => session.Query<Partner>().ThenBy(x => x.Description)).Message);
    }

    [Fact]
    public async Task A_query_is_paged_once_and_a_negative_offset_or_limit_is_refused_by_the_call()
    {
        using var store = CreateStore();
        // The connection is never opened: a query that reached the database would fail another way.
        await using var session = new InfobaseSession(new NpgsqlConnection("Host=localhost"), store);

        var paged = session.Query<Partner>().Page(offset: 40, limit: 20);

        var again = Assert.Throws<InvalidOperationException>(() => paged.Page(offset: 60, limit: 20));
        var offset = Assert.Throws<ArgumentOutOfRangeException>(() => session.Query<Partner>().Page(offset: -1));
        var limit = Assert.Throws<ArgumentOutOfRangeException>(() => session.Query<Partner>().Page(limit: -1));

        Assert.Equal(
            "The query over the catalog 'partners' has a page already: every call answers a query of its own, "
            + "so Page is asked of the query this one was built from.",
            again.Message);
        Assert.Equal("offset", offset.ParamName);
        Assert.Contains("The offset of a page cannot be negative.", offset.Message);
        Assert.Equal("limit", limit.ParamName);
        Assert.Contains("The limit of a page cannot be negative.", limit.Message);
    }

    [Fact]
    public async Task Every_call_answers_a_query_of_its_own_so_that_two_are_built_from_one()
    {
        using var store = CreateStore();
        // The connection is never opened: a query that reached the database would fail another way.
        await using var session = new InfobaseSession(new NpgsqlConnection("Host=localhost"), store);

        var open = session.Query<Partner>().Where(x => x.Lead == Owner);
        var sorted = open.OrderBy(x => x.Description);
        var paged = open.Page(offset: 40, limit: 20);

        Assert.Contains("ORDER BY \"description\", \"id\"", sorted.ToStatement().Text);
        Assert.DoesNotContain("LIMIT", sorted.ToStatement().Text);
        Assert.Contains("ORDER BY \"code\", \"id\"\nLIMIT @p1\nOFFSET @p2", paged.ToStatement().Text);
        Assert.DoesNotContain("ORDER BY \"description\"", paged.ToStatement().Text);

        // The query they were built from has neither the order nor the page.
        Assert.Equal(store.Sql.Select<Partner>(x => x.Lead == Owner).Text, open.ToStatement().Text);
    }

    [Fact]
    public async Task A_key_of_an_order_names_a_stored_field_of_the_element_alone()
    {
        using var store = CreateStore();
        // The connection is never opened: a query that reached the database would fail another way.
        await using var session = new InfobaseSession(new NpgsqlConnection("Host=localhost"), store);

        // The statement is built by the last call: the refusal comes there, before the database is touched.
        Assert.Equal(
            "'Version' is not a stored field of the catalog 'partners' and cannot be used in its order.",
            (await Assert.ThrowsAsync<NotSupportedException>(() => session.Query<Partner>().OrderBy(x => x.Version).ToListAsync(Ct))).Message);
        Assert.Equal(
            "'CodePrefix' is not a stored field of the catalog 'partners' and cannot be used in its order.",
            Assert.Throws<NotSupportedException>(() => session.Query<Partner>().OrderBy(x => x.CodePrefix).ToStatement()).Message);

        // A standard attribute the catalog does not store is no field of an order either.
        Assert.Equal(
            "'Code' is not a stored field of the catalog 'countries' and cannot be used in its order.",
            Assert.Throws<NotSupportedException>(() => session.Query<Country>().OrderBy(x => x.Code).ToStatement()).Message);

        // Anything but a field of the element is refused: a member of a field, a comparison, an object of keys.
        const string only = "Only a stored field of the element itself can order the elements of a catalog, like x => x.Code: ";
        Assert.Equal(
            only + "x.Code.Length.",
            Assert.Throws<NotSupportedException>(() => session.Query<Partner>().OrderBy(x => x.Code!.Length).ToStatement()).Message);
        Assert.StartsWith(
            only,
            Assert.Throws<NotSupportedException>(() => session.Query<Partner>().OrderBy(x => x.Id == Owner).ToStatement()).Message);
        Assert.StartsWith(
            only,
            Assert.Throws<NotSupportedException>(() => session.Query<Partner>().OrderBy(x => new { x.Code, x.Description }).ToStatement()).Message);
    }

    [Fact]
    public async Task A_condition_of_a_query_is_refused_as_a_condition_of_a_reader_is()
    {
        using var store = CreateStore();
        // The connection is never opened: a query that reached the database would fail another way.
        await using var session = new InfobaseSession(new NpgsqlConnection("Host=localhost"), store);

        var refused = await Assert.ThrowsAsync<NotSupportedException>(
            () => session.Query<Partner>().Where(x => x.Version == 1L).ToListAsync(Ct));

        Assert.Equal(
            "'Version' is not a stored field of the catalog 'partners' and cannot be used in its condition.",
            refused.Message);
    }

    [Fact]
    public async Task A_class_that_is_no_catalog_of_the_store_is_refused_at_the_query()
    {
        using var store = new InfobaseStore(options => options
            .WithConnectionString("Host=localhost")
            .Catalog<Partner>());
        // The connection is never opened: a query that reached the database would fail another way.
        await using var session = new InfobaseSession(new NpgsqlConnection("Host=localhost"), store);

        Assert.Contains("is not a catalog of this store", Assert.Throws<InvalidOperationException>(() => session.Query<Country>()).Message);
    }

    [Fact]
    public async Task A_query_over_the_documents_of_a_document_kind_is_the_statement_of_a_reader_with_its_keys_and_its_page()
    {
        using var store = CreateDocumentStore();
        // The connection is never opened: a query that reached the database would fail another way.
        await using var session = new InfobaseSession(new NpgsqlConnection("Host=localhost"), store);

        var open = session.Query<Receipt>().Where(x => x.Number == "5");

        // Without a key the documents come in the order of the document kind, by their date; a key replaces it, and the id ends it.
        Assert.Equal(store.Sql.Select<Receipt>(x => x.Number == "5").Text, open.ToStatement().Text);
        Assert.Contains("ORDER BY \"date\" DESC, \"id\"", open.OrderByDescending(x => x.Date).ToStatement().Text);
        Assert.Contains("ORDER BY \"number\", \"store\" DESC, \"id\"", open.OrderBy(x => x.Number).ThenByDescending(x => x.Store).ToStatement().Text);
        Assert.Contains("ORDER BY \"date\", \"id\"\nLIMIT @p1\nOFFSET @p2", open.Page(offset: 40, limit: 20).ToStatement().Text);

        // The statement is built by the last call: the refusal comes there, before the database is touched.
        Assert.Equal(
            "'NumberPrefix' is not a stored field of the document kind 'document_receipts' and cannot be used in its order.",
            Assert.Throws<NotSupportedException>(() => session.Query<Receipt>().OrderBy(x => x.NumberPrefix).ToStatement()).Message);
        Assert.Equal(
            "Only a stored field of the document itself can order the documents of a document kind, like x => x.Number: x.Date.Month.",
            Assert.Throws<NotSupportedException>(() => session.Query<Receipt>().OrderBy(x => x.Date.Month).ToStatement()).Message);
        Assert.Equal(
            "'NumberPrefix' is not a stored field of the document kind 'document_receipts' and cannot be used in its condition.",
            (await Assert.ThrowsAsync<NotSupportedException>(() => session.Query<Receipt>().Where(x => x.NumberPrefix == "AB").ToListAsync(Ct))).Message);

        // The prefix of a number is no column, and a standard attribute the document kind does not store is no field of a query either.
        Assert.Equal(
            "'Number' is not a stored field of the document kind 'document_adjustments' and cannot be used in its condition.",
            (await Assert.ThrowsAsync<NotSupportedException>(() => session.Query<Adjustment>().Where(x => x.Number == "5").ToListAsync(Ct))).Message);
        Assert.Equal(
            "The document itself is not a condition: compare its fields, like x => x.Number == number.",
            (await Assert.ThrowsAsync<NotSupportedException>(() => session.Query<Receipt>().Where(x => x == null).ToListAsync(Ct))).Message);
        Assert.Equal(
            "The query over the document kind 'document_receipts' is ordered already: a key after the first goes by ThenBy or ThenByDescending.",
            Assert.Throws<InvalidOperationException>(() => open.OrderBy(x => x.Date).OrderBy(x => x.Number)).Message);
    }

    private static InfobaseStore CreateStore() => new(options => options
        .WithConnectionString("Host=localhost")
        .Catalog<Partner>()
        .Catalog<Country>());

    private static InfobaseStore CreateDocumentStore() => new(options => options
        .WithConnectionString("Host=localhost")
        .Catalog<Warehouse>()
        .Catalog<Partner>()
        .Document<Receipt>()
        .Document<SaleInvoice>()
        .Document<Adjustment>());
}
