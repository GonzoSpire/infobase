using System.Data;
using System.Linq.Expressions;
using Infobase.Catalogs;
using Infobase.Documents;
using Infobase.IntegrationTests.Support;
using Infobase.Registers;
using Infobase.Tests.Samples;
using Npgsql;
using Xunit;

namespace Infobase.IntegrationTests;

// The documents against PostgreSQL. The tables are shared with the other tests and with the earlier
// runs on one server: a test numbers its documents under a prefix no other test uses, and reads the
// documents of that prefix alone.
[Collection(PostgresFixture.CollectionName)]
public sealed class DocumentTests(PostgresFixture fixture)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_document_written_without_a_number_gets_the_next_one_of_the_period_of_its_date_and_is_read_updated_marked_and_deleted()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore();
        await using var session = await store.OpenSessionAsync(Ct);
        var prefix = Token(8);
        var day = store.Local(2026, 3, 15, 12, 30, 45);

        // The date is kept to a second, and neither flag of the object reaches the row.
        var receipt = new Receipt { Date = day.AddMilliseconds(500), NumberPrefix = prefix, Posted = true, DeletionMark = true };
        await session.InsertAsync(receipt, Ct);

        Assert.Equal(prefix + "001", receipt.Number);
        Assert.NotEqual(0L, receipt.Version);
        var stored = await session.GetAsync<Receipt>(receipt.Id, Ct);
        Assert.Equal(prefix + "001", stored!.Number);
        Assert.Equal(day, stored.Date);
        Assert.Equal(receipt.Version, stored.Version);
        Assert.False(stored.Posted);
        Assert.False(stored.DeletionMark);

        // The next one of the period follows, and another period starts from one again.
        var second = new Receipt { Date = day.AddDays(1), NumberPrefix = prefix };
        await session.InsertAsync(second, Ct);
        var lastYear = new Receipt { Date = store.Local(2025, 6, 1), NumberPrefix = prefix };
        await session.InsertAsync(lastYear, Ct);

        Assert.Equal(prefix + "002", second.Number);
        Assert.Equal(prefix + "001", lastYear.Number);

        // A number given by hand is kept as it is. One that is stored already in the period is refused; in another period it is another number.
        var given = new Receipt { Date = day, Number = prefix + "900" };
        await session.InsertAsync(given, Ct);
        var sameNumber = new Receipt { Date = day.AddDays(2), Number = prefix + "900" };
        var notUnique = await Assert.ThrowsAsync<InvalidOperationException>(() => session.InsertAsync(sameNumber, Ct));
        var nextYear = new Receipt { Date = store.Local(2027, 1, 1), Number = prefix + "900" };
        await session.InsertAsync(nextYear, Ct);

        Assert.Equal(
            $"The number '{prefix}900' of the document '{sameNumber.Id}' is not unique among the documents of the year of the date {sameNumber.Date:O} "
            + "in the document kind 'document_receipts'.",
            notUnique.Message);
        Assert.Null(await session.GetAsync<Receipt>(sameNumber.Id, Ct));

        // A document is found by its number in the period of a date, and any date of the period finds it.
        Assert.Equal(given.Id, (await session.FindByNumberAsync<Receipt>(prefix + "900", day, Ct))!.Id);
        Assert.Equal(nextYear.Id, (await session.FindByNumberAsync<Receipt>(prefix + "900", store.Local(2027, 7, 1), Ct))!.Id);
        Assert.Null(await session.FindByNumberAsync<Receipt>(prefix + "900", store.Local(2025, 1, 1), Ct));
        Assert.Null(await session.FindByNumberAsync<Receipt>(prefix + "777", day, Ct));
        Assert.Equal(
            "The numbers of the document kind 'document_receipts' are unique within the year of the date of the document: give the date of the document to find.",
            (await Assert.ThrowsAsync<InvalidOperationException>(() => session.FindByNumberAsync<Receipt>(prefix + "900", cancellationToken: Ct))).Message);

        // A query answers the documents of the prefix in the order asked, and counts them.
        Expression<Func<Receipt, bool>> mine = x => x.Number!.StartsWith(prefix);
        var query = session.Query<Receipt>().Where(mine);
        var documents = await query.OrderBy(x => x.Number).ThenBy(x => x.Date).ToListAsync(Ct);
        Assert.Equal([lastYear.Id, receipt.Id, second.Id, given.Id, nextYear.Id], documents.Select(document => document.Id).ToArray());
        Assert.All(documents, document => Assert.NotEqual(0L, document.Version));
        Assert.Equal(5L, await query.CountAsync(Ct));

        // An update writes the document as it was read, with a number which is free in the period of its date.
        var renamed = await session.GetAsync<Receipt>(receipt.Id, Ct);
        renamed!.Number = prefix + "002";
        Assert.Contains("is not unique among the documents of the year", (await Assert.ThrowsAsync<InvalidOperationException>(() => session.UpdateAsync(renamed, Ct))).Message);
        renamed.Number = prefix + "005";
        await session.UpdateAsync(renamed, Ct);
        Assert.Equal(prefix + "005", (await session.GetAsync<Receipt>(renamed.Id, Ct))!.Number);

        // A document moved to another period by its date is found there by its number, and an object read before the change is refused.
        var stale = await session.GetAsync<Receipt>(second.Id, Ct);
        second.Date = store.Local(2025, 7, 1);
        await session.UpdateAsync(second, Ct);
        Assert.Equal(
            $"The document '{second.Id}' of the document kind 'document_receipts' was changed by another session since it was read: read it again and repeat the change.",
            (await Assert.ThrowsAsync<InvalidOperationException>(() => session.UpdateAsync(stale!, Ct))).Message);
        Assert.Equal(second.Id, (await session.FindByNumberAsync<Receipt>(prefix + "002", store.Local(2025, 8, 1), Ct))!.Id);

        // The mark is the library's: an update leaves it, and clearing it writes the row again.
        await session.SetDeletionMarkAsync<Receipt>(given.Id, cancellationToken: Ct);
        var marked = await session.GetAsync<Receipt>(given.Id, Ct);
        Assert.True(marked!.DeletionMark);
        marked.Date = day.AddDays(3);
        await session.UpdateAsync(marked, Ct);
        Assert.True((await session.GetAsync<Receipt>(given.Id, Ct))!.DeletionMark);
        await session.SetDeletionMarkAsync<Receipt>(given.Id, mark: false, cancellationToken: Ct);
        Assert.False((await session.GetAsync<Receipt>(given.Id, Ct))!.DeletionMark);

        // A delete by a version the document no longer has is refused; by its id it goes, and the number it was the greatest one is given again.
        var deleted = await session.GetAsync<Receipt>(nextYear.Id, Ct);
        Assert.Equal(
            $"The document '{nextYear.Id}' of the document kind 'document_receipts' was changed by another session since it was read: read it again and repeat the change.",
            (await Assert.ThrowsAsync<InvalidOperationException>(() => session.DeleteAsync<Receipt>(nextYear.Id, deleted!.Version + 1, Ct))).Message);
        await session.DeleteAsync<Receipt>(nextYear.Id, deleted!.Version, Ct);
        Assert.Null(await session.GetAsync<Receipt>(nextYear.Id, Ct));
        var again = new Receipt { Date = store.Local(2027, 2, 1), NumberPrefix = prefix };
        await session.InsertAsync(again, Ct);

        Assert.Equal(prefix + "001", again.Number);
    }

    [Fact]
    public async Task A_document_is_numbered_in_ReadCommitted_alone()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore();
        await using var session = await store.OpenSessionAsync(Ct);
        var prefix = Token(8);
        var day = store.Local(2026, 3, 15);

        await session.BeginTransactionAsync(IsolationLevel.RepeatableRead, Ct);
        var numbered = new Receipt { Date = day, NumberPrefix = prefix };
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => session.InsertAsync(numbered, Ct));
        Assert.Equal(
            "The document kind 'document_receipts' gives numbers to documents written without one, which reads the greatest number stored before it writes: "
            + "number its documents in a transaction of the isolation level ReadCommitted.",
            error.Message);

        // A number given by hand is written as in any document kind: it takes no lock and reads nothing.
        var given = new Receipt { Date = day, Number = prefix + "050" };
        await session.InsertAsync(given, Ct);
        await session.CommitAsync(Ct);

        Assert.Null(numbered.Number);
        Assert.Null(await session.GetAsync<Receipt>(numbered.Id, Ct));
        Assert.Equal(prefix + "050", (await session.GetAsync<Receipt>(given.Id, Ct))!.Number);
    }

    [Fact]
    public async Task Two_sessions_never_take_one_number_and_the_second_waits_for_the_first()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore();
        await using var first = await store.OpenSessionAsync(Ct);
        await using var second = await store.OpenSessionAsync(Ct);
        var prefix = Token(8);
        var day = store.Local(2026, 3, 15);

        // The lock of the series lives until the transaction ends: the first write holds it with its transaction open.
        await first.BeginTransactionAsync(cancellationToken: Ct);
        var held = new Receipt { Date = day, NumberPrefix = prefix };
        await first.InsertAsync(held, Ct);
        var waited = new Receipt { Date = day, NumberPrefix = prefix };
        using var writes = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var waiting = second.InsertAsync(waited, writes.Token);
        try
        {
            await TestSupport.WaitUntilWaitingForALockAsync(first, 1);
            Assert.False(waiting.IsCompleted);

            await first.CommitAsync(Ct);
            await waiting;
        }
        finally
        {
            // Whatever the test saw, the write ends here: a session disposed under a write still running races the closing of its connection, and the desync of that race would hide the failure of the test.
            await TestSupport.EndAsync(writes, waiting);
        }

        Assert.Equal(prefix + "001", held.Number);
        Assert.Equal(prefix + "002", waited.Number);
    }

    [Fact]
    public async Task The_period_of_a_number_is_cut_from_the_date_in_the_zone_of_the_store()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var behind = fixture.CreateStore(timeZone: TimeZoneInfo.FindSystemTimeZoneById("Etc/GMT+12"));
        await using var ahead = fixture.CreateStore(timeZone: TimeZoneInfo.FindSystemTimeZoneById("Pacific/Kiritimati"));
        var prefix = Token(8);

        // The last hours of 2025 by UTC are still 2025 twelve hours behind it, and already 2026 fourteen hours ahead of it: one year of each clock, and two documents in it.
        var late = new DateTimeOffset(2025, 12, 31, 23, 30, 0, TimeSpan.Zero);
        var afterMidnight = new DateTimeOffset(2026, 1, 1, 0, 30, 0, TimeSpan.Zero);
        await using (var session = await behind.OpenSessionAsync(Ct))
        {
            var first = new Receipt { Date = late, NumberPrefix = prefix };
            await session.InsertAsync(first, Ct);
            var second = new Receipt { Date = afterMidnight, NumberPrefix = prefix };
            await session.InsertAsync(second, Ct);

            Assert.Equal(prefix + "001", first.Number);
            Assert.Equal(prefix + "002", second.Number);
            Assert.Equal(second.Id, (await session.FindByNumberAsync<Receipt>(prefix + "002", late, Ct))!.Id);
        }

        // The period of the number is cut by PostgreSQL in the zone of each store: a year of another clock is another series, and the store ahead numbers its own from one.
        await using var other = await ahead.OpenSessionAsync(Ct);
        var firstOfTheYear = new Receipt { Date = late, NumberPrefix = prefix };
        await other.InsertAsync(firstOfTheYear, Ct);
        var secondOfTheYear = new Receipt { Date = afterMidnight, NumberPrefix = prefix };
        await other.InsertAsync(secondOfTheYear, Ct);

        Assert.Equal(prefix + "001", firstOfTheYear.Number);
        Assert.Equal(prefix + "002", secondOfTheYear.Number);
        Assert.Equal(secondOfTheYear.Id, (await other.FindByNumberAsync<Receipt>(prefix + "002", afterMidnight, Ct))!.Id);
        Assert.Null(await other.FindByNumberAsync<Receipt>(prefix + "002", new DateTimeOffset(2025, 12, 30, 0, 0, 0, TimeSpan.Zero), Ct));
    }

    [Fact]
    public async Task A_reference_which_names_a_document_is_checked_and_what_refers_to_a_document_is_read()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore(checkReferences: true);
        await using var session = await store.OpenSessionAsync(Ct);
        var day = store.Local(2026, 3, 15);
        var receipt = new Receipt { Date = day };
        await session.InsertAsync(receipt, Ct);

        var missing = Guid.NewGuid();
        var adjustment = new Adjustment { Date = day, Corrects = missing };
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => session.InsertAsync(adjustment, Ct));
        Assert.Equal(
            $"The requisite 'Corrects' of the document '{adjustment.Id}' names the document '{missing}' of the document kind 'document_receipts', which is not stored.",
            refused.Message);
        Assert.Null(await session.GetAsync<Adjustment>(adjustment.Id, Ct));

        // The empty reference names no document, and passes.
        adjustment.Corrects = receipt;
        await session.InsertAsync(adjustment, Ct);

        // An update is checked as an insert is: nothing is written while a reference names no stored document.
        var stored = await session.GetAsync<Adjustment>(adjustment.Id, Ct);
        stored!.Invoice = Guid.NewGuid();
        var notWritten = await Assert.ThrowsAsync<InvalidOperationException>(() => session.UpdateAsync(stored, Ct));
        Assert.Equal(
            $"The requisite 'Invoice' of the document '{stored.Id}' names the document '{stored.Invoice!.Value.Id}' of the document kind 'document_sale_invoices', which is not stored.",
            notWritten.Message);
        Assert.Null((await session.GetAsync<Adjustment>(adjustment.Id, Ct))!.Invoice);

        // What refers to a document: every field which is a reference to it, and every register it is the recorder in.
        var invoice = new SaleInvoice { Date = day };
        await session.InsertAsync(invoice, Ct);
        stored.Invoice = invoice;
        await session.UpdateAsync(stored, Ct);
        var movements = TestSupport.Movements(TestSupport.DocumentIncome(Guid.NewGuid(), Guid.NewGuid(), 3m));
        movements.Period = day;
        movements.Recorder = receipt.Id;
        await session.WriteAsync(movements, Ct);

        Assert.Equal(
            [("document_adjustments", "Corrects", 1L), ("document_stock", "Recorder", 1L)],
            (await session.UsedByAsync<Receipt>(receipt.Id, Ct)).Select(use => (use.Name, use.Field, use.Count)).ToArray());
        Assert.Equal(
            [("document_adjustments", "Invoice", 1L)],
            (await session.UsedByAsync<SaleInvoice>(invoice.Id, Ct)).Select(use => (use.Name, use.Field, use.Count)).ToArray());
        Assert.Empty(await session.UsedByAsync<Payment>(Guid.NewGuid(), Ct));
    }

    [Fact]
    public async Task A_set_whose_recorder_names_no_stored_document_of_the_kinds_the_register_declares_is_refused()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore(checkReferences: true);
        await using var session = await store.OpenSessionAsync(Ct);
        var day = store.Local(2026, 3, 15);
        var warehouse = Guid.NewGuid();
        var missing = Guid.NewGuid();
        var set = new RegisterSet<DocumentStockMovement>
        {
            Period = day,
            Recorder = missing,
            Records = { TestSupport.DocumentIncome(warehouse, Guid.NewGuid(), 3m) },
        };

        // The recorder is read before anything is written, as a reference is.
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => session.WriteAsync(set, Ct));
        Assert.Equal(
            $"Nothing was written to the register 'document_stock': the recorder '{missing}' of its set names no stored document of the document kinds 'document_receipts', 'document_sale_invoices'.",
            refused.Message);
        Assert.Empty(await session.RecordsAsync<DocumentStockMovement>(x => x.Recorder == missing, Ct));

        // A stored document of either kind the register declares passes.
        var receipt = new Receipt { Date = day };
        await session.InsertAsync(receipt, Ct);
        var invoice = new SaleInvoice { Date = day };
        await session.InsertAsync(invoice, Ct);
        set.Recorder = receipt;
        await session.WriteAsync(set, Ct);
        set.Recorder = invoice;
        await session.WriteAsync(set, Ct);

        Assert.Equal(2, (await session.RecordsAsync<DocumentStockMovement>(x => x.Warehouse == warehouse, Ct)).Count);
    }

    // A prefix of a number with a random start: unique over the runs on one server.
    private static string Token(int length) => Guid.NewGuid().ToString("N")[..length].ToUpperInvariant();
}
