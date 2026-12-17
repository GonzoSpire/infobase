using Infobase.Catalogs;
using Infobase.Documents;
using Infobase.IntegrationTests.Support;
using Infobase.Registers;
using Infobase.Tests.Samples;
using Npgsql;
using Xunit;

namespace Infobase.IntegrationTests;

// The posting of a document against PostgreSQL. The tables are shared with the other tests and with
// the earlier runs on one server: a test posts documents of its own, numbered under a prefix no other
// test uses, with movements on dimensions of its own.
[Collection(PostgresFixture.CollectionName)]
public sealed class PostingTests(PostgresFixture fixture)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_posting_writes_a_new_document_with_its_movements_and_a_posting_again_replaces_them()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore();
        await using var session = await store.OpenSessionAsync(Ct);
        var day = store.Local(2026, 3, 15, 12, 0, 0);
        var warehouse = Guid.NewGuid();
        var nomenclature = Guid.NewGuid();
        var invoice = new SaleInvoice { Date = day, NumberPrefix = Token(8) };

        // The recorder of every set is the document, and a set which names no period takes the date of the document.
        await session.PostAsync(new Posting(invoice)
        {
            TestSupport.Movements(TestSupport.DocumentIncome(warehouse, nomenclature, 10m)),
            TestSupport.Movements(TestSupport.Sale(warehouse, 4m)),
        }, Ct);

        Assert.True(invoice.Posted);
        Assert.NotEqual(0L, invoice.Version);
        Assert.Equal(invoice.NumberPrefix + "001", invoice.Number);
        var stored = await session.GetAsync<SaleInvoice>(invoice.Id, Ct);
        Assert.True(stored!.Posted);
        Assert.Equal(day, stored.Date);
        Assert.False(stored.DeletionMark);

        var stock = Assert.Single(await session.RecordsAsync<DocumentStockMovement>(x => x.Recorder == invoice.Id, Ct));
        Assert.Equal(MovementType.Income, stock.Movement);
        Assert.Equal(10m, stock.Quantity);
        Assert.Equal(day, stock.Period);
        Assert.Equal(1, stock.LineNumber);
        var sale = Assert.Single(await session.RecordsAsync<DocumentSale>(x => x.Recorder == invoice.Id, Ct));
        Assert.Equal(4m, sale.Quantity);
        Assert.Equal(day, sale.Period);

        // A register which declares the kind and gets no set this time loses the movements the document had.
        await session.PostAsync(new Posting(stored)
        {
            TestSupport.Movements(TestSupport.DocumentIncome(warehouse, nomenclature, 6m)),
            TestSupport.Movements(TestSupport.Reserve(warehouse, nomenclature, 2m)),
        }, Ct);

        Assert.True(stored.Posted);
        Assert.Equal(6m, Assert.Single(await session.RecordsAsync<DocumentStockMovement>(x => x.Recorder == invoice.Id, Ct)).Quantity);
        Assert.Empty(await session.RecordsAsync<DocumentSale>(x => x.Recorder == invoice.Id, Ct));

        // The records of a periodic information register take the period of the date, rounded as a write rounds it: to the day.
        var reserve = Assert.Single(await session.RecordsAsync<DocumentReserve>(x => x.Recorder == invoice.Id, Ct));
        Assert.Equal(store.Local(2026, 3, 15), reserve.Period);
        Assert.Equal(2m, reserve.Quantity);

        // A posting with no set takes the movements of the document from every register which declares its kind.
        var read = await session.GetAsync<SaleInvoice>(invoice.Id, Ct);
        await session.PostAsync(new Posting(read!), Ct);
        Assert.Empty(await session.RecordsAsync<DocumentStockMovement>(x => x.Recorder == invoice.Id, Ct));
        Assert.Empty(await session.RecordsAsync<DocumentReserve>(x => x.Recorder == invoice.Id, Ct));
        Assert.True(read!.Posted);
    }

    [Fact]
    public async Task The_totals_follow_the_movements_of_a_posting_an_unposting_and_a_deletion_mark()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore();
        await using var session = await store.OpenSessionAsync(Ct);
        var day = store.Local(2026, 3, 15, 12, 0, 0);
        var april = store.Local(2026, 4, 1);
        var warehouse = Guid.NewGuid();
        var nomenclature = Guid.NewGuid();
        var income = TestSupport.Movements(TestSupport.DocumentIncome(warehouse, nomenclature, 10m));

        // The totals are of the whole register: they are built again before a row of them is relied on.
        await session.RecalculateTotalsAsync<DocumentStockMovement>(cancellationToken: Ct);
        Assert.Equal(0m, await OnHandAsync(session, april, warehouse, nomenclature));

        var invoice = new SaleInvoice { Date = day, NumberPrefix = Token(8) };
        await session.PostAsync(new Posting(invoice) { income }, Ct);
        Assert.Equal(10m, await OnHandAsync(session, april, warehouse, nomenclature));

        // An unposting takes the movements and clears the flag; the document stays with its number.
        await session.UnpostAsync<SaleInvoice>(invoice.Id, invoice.Version, Ct);
        Assert.Equal(0m, await OnHandAsync(session, april, warehouse, nomenclature));
        var unposted = await session.GetAsync<SaleInvoice>(invoice.Id, Ct);
        Assert.False(unposted!.Posted);
        Assert.Equal(invoice.Number, unposted.Number);
        Assert.Empty(await session.RecordsAsync<DocumentStockMovement>(x => x.Recorder == invoice.Id, Ct));

        // A posting of the document read after the unposting writes the movements again.
        await session.PostAsync(new Posting(unposted) { income }, Ct);
        Assert.Equal(10m, await OnHandAsync(session, april, warehouse, nomenclature));
        var posted = await session.GetAsync<SaleInvoice>(invoice.Id, Ct);
        Assert.True(posted!.Posted);

        // A deletion mark takes the movements of the document with the flag.
        await session.SetDeletionMarkAsync<SaleInvoice>(invoice.Id, cancellationToken: Ct);
        Assert.Equal(0m, await OnHandAsync(session, april, warehouse, nomenclature));
        Assert.Empty(await session.RecordsAsync<DocumentStockMovement>(x => x.Recorder == invoice.Id, Ct));
        var marked = await session.GetAsync<SaleInvoice>(invoice.Id, Ct);
        Assert.True(marked!.DeletionMark);
        Assert.False(marked.Posted);

        // A marked document is not posted, and an unposting of it is allowed, as it changes nothing it still has.
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => session.PostAsync(new Posting(marked) { income }, Ct));
        Assert.Equal(
            $"The document '{invoice.Id}' of the document kind 'document_sale_invoices' is marked for deletion and cannot be posted: clear the mark first.",
            refused.Message);
        await session.UnpostAsync<SaleInvoice>(invoice.Id, cancellationToken: Ct);
        Assert.Equal(0m, await OnHandAsync(session, april, warehouse, nomenclature));

        // Clearing the mark brings nothing back: the document is posted again to write its movements.
        await session.SetDeletionMarkAsync<SaleInvoice>(invoice.Id, mark: false, cancellationToken: Ct);
        Assert.Equal(0m, await OnHandAsync(session, april, warehouse, nomenclature));
        var cleared = await session.GetAsync<SaleInvoice>(invoice.Id, Ct);
        Assert.False(cleared!.DeletionMark);
        Assert.False(cleared.Posted);
        await session.PostAsync(new Posting(cleared) { income }, Ct);
        Assert.Equal(10m, await OnHandAsync(session, april, warehouse, nomenclature));

        // A delete takes the document with its movements.
        await session.DeleteAsync<SaleInvoice>(invoice.Id, cancellationToken: Ct);
        Assert.Null(await session.GetAsync<SaleInvoice>(invoice.Id, Ct));
        Assert.Equal(0m, await OnHandAsync(session, april, warehouse, nomenclature));
    }

    [Fact]
    public async Task A_posting_refused_by_a_reference_writes_nothing_and_leaves_the_transaction_of_the_caller_usable()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore(checkReferences: true);
        await using var session = await store.OpenSessionAsync(Ct);
        var day = store.Local(2026, 3, 15);
        var warehouse = Guid.NewGuid();
        var missing = Guid.NewGuid();
        var invoice = new SaleInvoice { Date = day, NumberPrefix = Token(8) };
        var sets = new Posting(invoice)
        {
            TestSupport.Movements(TestSupport.DocumentIncome(warehouse, Guid.NewGuid(), 10m)),
            TestSupport.Movements(new DocumentSale { Warehouse = warehouse, Quantity = 4m, Customer = missing }),
        };

        await session.BeginTransactionAsync(cancellationToken: Ct);
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => session.PostAsync(sets, Ct));
        Assert.Equal(
            $"Nothing was written to the register 'document_sales': the requisite 'Customer' of its records names the element '{missing}' of the catalog 'partners', "
            + "which is not stored.",
            refused.Message);

        // The refusal came before the first statement of the write: neither the document nor its movements went, and the transaction goes on.
        Assert.Null(await session.GetAsync<SaleInvoice>(invoice.Id, Ct));
        Assert.Empty(await session.RecordsAsync<DocumentStockMovement>(x => x.Recorder == invoice.Id, Ct));
        await using (var command = new NpgsqlCommand("SELECT 1", session.Connection, session.Transaction))
        {
            Assert.Equal(1, (int)(await command.ExecuteScalarAsync(Ct))!);
        }

        await session.RollbackAsync(Ct);

        // Without a transaction the posting is refused the same way.
        await Assert.ThrowsAsync<InvalidOperationException>(() => session.PostAsync(sets, Ct));
        Assert.Null(await session.GetAsync<SaleInvoice>(invoice.Id, Ct));
    }

    [Fact]
    public async Task A_posting_of_a_document_changed_by_another_session_is_refused_and_the_movements_stay()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore();
        await using var first = await store.OpenSessionAsync(Ct);
        await using var second = await store.OpenSessionAsync(Ct);
        var day = store.Local(2026, 3, 15);
        var invoice = new SaleInvoice { Date = day, NumberPrefix = Token(8) };
        await first.PostAsync(new Posting(invoice) { TestSupport.Movements(TestSupport.DocumentIncome(Guid.NewGuid(), Guid.NewGuid(), 10m)) }, Ct);

        // The object of the first session was read before the second changed the document: a posting writes it as an update does, by its version.
        var stale = await first.GetAsync<SaleInvoice>(invoice.Id, Ct);
        var current = await second.GetAsync<SaleInvoice>(invoice.Id, Ct);
        current!.Date = day.AddDays(1);
        await second.UpdateAsync(current, Ct);

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(
            () => first.PostAsync(new Posting(stale!) { TestSupport.Movements(TestSupport.DocumentIncome(Guid.NewGuid(), Guid.NewGuid(), 99m)) }, Ct));
        Assert.Equal(
            $"The document '{invoice.Id}' of the document kind 'document_sale_invoices' was changed by another session since it was read: read it again and repeat the change.",
            refused.Message);

        // The document is written first: its refusal leaves the registers as they were.
        var movements = await first.RecordsAsync<DocumentStockMovement>(x => x.Recorder == invoice.Id, Ct);
        Assert.Equal(10m, Assert.Single(movements).Quantity);
    }

    // What is on hand in a store for goods at the start of a moment, as the balance of the register says.
    private static async Task<decimal> OnHandAsync(InfobaseSession session, DateTimeOffset moment, Guid warehouse, Guid nomenclature)
    {
        var balances = await session.BalanceAsync<DocumentStockMovement>(moment, x => x.Warehouse == warehouse && x.Nomenclature == nomenclature, cancellationToken: Ct);
        return balances.Sum(balance => balance.Quantity);
    }

    // A prefix of a number with a random start: unique over the runs on one server.
    private static string Token(int length) => Guid.NewGuid().ToString("N")[..length].ToUpperInvariant();
}
