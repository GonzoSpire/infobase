using Infobase.Catalogs;
using Infobase.Documents;
using Infobase.Registers;
using Infobase.Tests.Samples;
using Npgsql;

namespace Infobase.Tests;

public sealed class DocumentWriteTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly Guid Id = Guid.Parse("11111111-1111-1111-1111-111111111111");

    private static readonly Guid Warehouse = Guid.Parse("22222222-2222-2222-2222-222222222222");

    private static readonly DateTimeOffset March15 = new(2026, 3, 15, 12, 30, 45, TimeSpan.FromHours(3));

    private static InfobaseStore CreateStore(bool checkReferences = false)
    {
        var store = new InfobaseStore(options =>
        {
            options.WithConnectionString("Host=localhost")
                .Register<StockMovement>()
                .Register<DocumentStockMovement>()
                .Register<DocumentSale>()
                .Register<DocumentReserve>()
                .Catalog<Warehouse>()
                .Catalog<Partner>()
                .Document<Receipt>()
                .Document<SaleInvoice>()
                .Document<Payment>()
                .Document<Adjustment>();

            if (checkReferences)
            {
                options.WithReferenceChecks();
            }
        });

        // The rules of the zone come from the data of .NET here: the preparation of a set rounds a period, and the connection is never opened.
        return store.WithZone();
    }

    // The connection is never opened: a refusal that reaches the database fails another way.
    private static InfobaseSession Session(InfobaseStore store) => new(new NpgsqlConnection("Host=localhost"), store);

    private static SaleInvoice Invoice() => new() { Id = Id, Number = "00000000005", Version = 7, Date = March15 };

    [Fact]
    public void A_new_document_gets_an_id_its_date_to_a_second_and_neither_flag_of_the_object()
    {
        using var store = CreateStore();
        var document = new Receipt { Date = March15.AddTicks(TimeSpan.TicksPerMillisecond * 789 + 10), Posted = true, DeletionMark = true, NumberPrefix = "AB" };

        InfobaseSession.Prepare(store.Model.GetDocument<Receipt>(), document, inserting: true);

        Assert.NotEqual(Guid.Empty, document.Id);
        Assert.Equal(March15, document.Date);
        Assert.False(document.Posted);
        Assert.False(document.DeletionMark);
        Assert.Equal("AB", document.NumberPrefix);
    }

    [Fact]
    public void A_stored_document_keeps_its_flags_and_gets_no_new_id()
    {
        using var store = CreateStore();
        var document = new SaleInvoice { Id = Id, Number = "00000000005", Version = 7, Date = March15, Posted = true, DeletionMark = true };

        InfobaseSession.Prepare(store.Model.GetDocument<SaleInvoice>(), document, inserting: false);

        Assert.Equal(Id, document.Id);
        Assert.True(document.Posted);
        Assert.True(document.DeletionMark);
    }

    [Fact]
    public void A_document_of_a_kind_without_numbers_keeps_no_number_and_no_prefix()
    {
        using var store = CreateStore();
        var document = new Adjustment { Date = March15, Number = "5", NumberPrefix = "AB" };

        InfobaseSession.Prepare(store.Model.GetDocument<Adjustment>(), document, inserting: true);

        Assert.Null(document.Number);
        Assert.Null(document.NumberPrefix);
    }

    [Fact]
    public void An_empty_prefix_is_no_prefix_and_an_empty_number_is_left_to_the_write()
    {
        using var store = CreateStore();
        var document = new Receipt { Date = March15, Number = string.Empty, NumberPrefix = string.Empty };

        InfobaseSession.Prepare(store.Model.GetDocument<Receipt>(), document, inserting: true);

        Assert.Null(document.NumberPrefix);
        Assert.Equal(string.Empty, document.Number);
    }

    [Fact]
    public void A_prefix_which_leaves_no_digit_is_refused()
    {
        using var store = CreateStore();
        var document = new Receipt { Date = March15, NumberPrefix = "01234567890" };

        // The id comes before the refusal, as the message names the document by it.
        var error = Assert.Throws<InvalidOperationException>(() => InfobaseSession.Prepare(store.Model.GetDocument<Receipt>(), document, inserting: true));
        Assert.Equal(
            $"The prefix '01234567890' of the number of the document '{document.Id}' leaves no digit in the number of the document kind 'document_receipts', "
            + "which has at most 11 characters.",
            error.Message);
    }

    [Fact]
    public void A_number_longer_than_the_kind_takes_is_refused()
    {
        using var store = CreateStore();
        var document = new Payment { Date = March15, Number = "123456789012" };

        var error = Assert.Throws<InvalidOperationException>(() => InfobaseSession.Prepare(store.Model.GetDocument<Payment>(), document, inserting: true));
        Assert.Equal(
            $"The number '123456789012' of the document '{document.Id}' has 12 characters; the number of the document kind 'document_payments' has at most 11.",
            error.Message);
    }

    [Fact]
    public async Task A_marked_document_is_not_posted()
    {
        using var store = CreateStore();
        await using var session = Session(store);
        var invoice = Invoice();
        invoice.DeletionMark = true;

        Assert.Equal(
            $"The document '{Id}' of the document kind 'document_sale_invoices' is marked for deletion and cannot be posted: clear the mark first.",
            (await Assert.ThrowsAsync<InvalidOperationException>(() => session.PostAsync(new Posting(invoice), Ct))).Message);
    }

    [Fact]
    public async Task A_set_of_a_register_the_document_kind_does_not_write_refuses_the_posting()
    {
        using var store = CreateStore();
        await using var session = Session(store);

        Assert.Equal(
            "The document kind 'document_sale_invoices' does not write the register 'stock': a register declares in Recorders the document kinds whose documents write it.",
            (await Assert.ThrowsAsync<InvalidOperationException>(
                () => session.PostAsync(new Posting(new SaleInvoice { Date = March15 }) { new RegisterSet<StockMovement>() }, Ct))).Message);
    }

    [Fact]
    public async Task A_set_of_a_class_which_is_no_register_of_the_store_refuses_the_posting()
    {
        using var store = CreateStore();
        await using var session = Session(store);

        Assert.Equal(
            "'Infobase.Tests.Samples.Setting' is not a register of this store. Add it with Register<T>() or RegisterFrom().",
            (await Assert.ThrowsAsync<InvalidOperationException>(
                () => session.PostAsync(new Posting(new SaleInvoice { Date = March15 }) { new RegisterSet<Setting>() }, Ct))).Message);
    }

    [Fact]
    public async Task Two_sets_of_one_register_refuse_the_posting()
    {
        using var store = CreateStore();
        await using var session = Session(store);

        Assert.Equal(
            $"The posting of the document '{Id}' has more than one set of the register 'document_sales': one set, one register.",
            (await Assert.ThrowsAsync<InvalidOperationException>(
                () => session.PostAsync(new Posting(Invoice()) { new RegisterSet<DocumentSale>(), new RegisterSet<DocumentSale>() }, Ct))).Message);
    }

    [Fact]
    public async Task Every_set_of_a_posting_takes_the_document_for_its_recorder_and_its_date_for_the_periods_it_names_none()
    {
        using var store = CreateStore();
        await using var session = Session(store);
        var stock = new RegisterSet<DocumentStockMovement> { Recorder = Guid.NewGuid() };
        var sale = new RegisterSet<DocumentSale> { Records = { new DocumentSale { Warehouse = Warehouse, Quantity = 3m } } };
        var reserves = new RegisterSet<DocumentReserve> { Records = { new DocumentReserve { Warehouse = Warehouse, Nomenclature = Warehouse } } };
        var invoice = new SaleInvoice { Date = March15 };

        // The connection is never opened: the write fails as its transaction opens, after the sets are prepared.
        await Assert.ThrowsAnyAsync<Exception>(() => session.PostAsync(new Posting(invoice) { stock, sale, reserves }, Ct));

        Assert.NotEqual(Guid.Empty, invoice.Id);
        Assert.Equal(invoice.Id, stock.Recorder);
        Assert.Equal(March15, stock.Period);
        Assert.Equal(invoice.Id, sale.Recorder);
        Assert.Equal(March15, sale.Period);
        Assert.Equal([March15], sale.Records.Select(record => record.Period).ToArray());
        Assert.Equal(invoice.Id, reserves.Recorder);

        // A periodic information register rounds the period of every record: to the day of the date.
        Assert.Equal([March15.Date], reserves.Records.Select(record => record.Period).ToArray());
        Assert.Equal([1], reserves.Records.Select(record => record.LineNumber).ToArray());
        Assert.False(invoice.Posted);
    }

    [Fact]
    public async Task A_period_a_set_names_is_kept_over_the_date_of_the_document()
    {
        using var store = CreateStore();
        await using var session = Session(store);
        // An accumulation register has one period for the whole set, which every record takes: the set names one, and it stays.
        var earlier = March15.AddDays(-2);
        var stock = new RegisterSet<DocumentStockMovement> { Period = earlier };
        var sale = new RegisterSet<DocumentSale> { Period = earlier, Records = { new DocumentSale { Warehouse = Warehouse, Period = March15 } } };
        var invoice = new SaleInvoice { Date = March15 };

        await Assert.ThrowsAnyAsync<Exception>(() => session.PostAsync(new Posting(invoice) { stock, sale }, Ct));

        Assert.Equal(earlier, stock.Period);
        Assert.Equal(earlier, sale.Period);
        Assert.Equal([earlier], sale.Records.Select(record => record.Period).ToArray());
    }
}
