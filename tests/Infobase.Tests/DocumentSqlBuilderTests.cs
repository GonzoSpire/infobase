using System.Text.RegularExpressions;
using Infobase.Catalogs;
using Infobase.Documents;
using Infobase.Registers;
using Infobase.Tests.Samples;
using Npgsql;

namespace Infobase.Tests;

public sealed class DocumentSqlBuilderTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly Guid Id = Guid.Parse("11111111-1111-1111-1111-111111111111");

    private static readonly Guid Store = Guid.Parse("22222222-2222-2222-2222-222222222222");

    private const long Read = 7;

    private static readonly DateTimeOffset March15 = new(2026, 3, 15, 12, 30, 45, TimeSpan.Zero);

    private const string ReceiptColumns = "\"id\", \"number\", \"number_period\", \"date\", \"posted\", \"deletion_mark\", \"store\"";

    private const string Version = "(\"xmin\"::text)::bigint AS \"version\"";

    private const string Returning = "RETURNING (\"xmin\"::text)::bigint";

    private const string RowVersion = "(\"xmin\"::text)::bigint";

    private const string NoElement = "'00000000-0000-0000-0000-000000000000'::uuid";

    // The period of the number of a receipt: its date, the parameter given first, cut to the year by PostgreSQL in the zone of the store, the parameter given second.
    private static string Year(int date, int zone) => $"date_trunc('year', @p{date} AT TIME ZONE @p{zone}) AT TIME ZONE @p{zone}";

    private static InfobaseStore CreateStore(bool checkReferences = false)
    {
        var store = new InfobaseStore(options =>
        {
            options.WithConnectionString("Host=localhost")
                .WithTimeZone(TimeZoneInfo.FindSystemTimeZoneById("UTC"))
                .Register<StockMovement>()
                .Register<DocumentStockMovement>()
                .Register<DocumentSale>()
                .Register<DocumentReserve>()
                .Register<Discount>()
                .Catalog<Nomenclature>()
                .Catalog<Partner>()
                .Catalog<Warehouse>()
                .Catalog<Currency>()
                .Document<Receipt>()
                .Document<SaleInvoice>()
                .Document<Payment>()
                .Document<Adjustment>();

            if (checkReferences)
            {
                options.WithReferenceChecks();
            }
        });

        Assert.Equal("UTC", store.Sql.TimeZoneId);
        return store;
    }

    private static Receipt Document() => new()
    {
        Id = Id,
        Number = "00000000005",
        Date = March15,
        Store = Store,
        Version = Read,
    };

    // The connection is never opened: a refusal that reaches the database fails another way.
    private static InfobaseSession Session(InfobaseStore store) => new(new NpgsqlConnection("Host=localhost"), store);

    [Fact]
    public void Every_document_kind_gets_its_schema_its_table_and_its_indexes()
    {
        using var store = CreateStore();
        var script = store.Sql.CreateScript();
        var documents = script[script.IndexOf("CREATE SCHEMA IF NOT EXISTS \"doc\";", StringComparison.Ordinal)..];

        Assert.Equal("""
            CREATE SCHEMA IF NOT EXISTS "doc";
            CREATE TABLE IF NOT EXISTS "doc"."document_receipts" (
                "id" uuid NOT NULL,
                "number" varchar(11) NOT NULL,
                "number_period" timestamptz NOT NULL,
                "date" timestamptz NOT NULL,
                "posted" boolean NOT NULL,
                "deletion_mark" boolean NOT NULL,
                "store" uuid,
                CONSTRAINT "pk_document_receipts" PRIMARY KEY ("id")
            );
            CREATE UNIQUE INDEX IF NOT EXISTS "ux_document_receipts_number" ON "doc"."document_receipts" ("number_period", "number");
            CREATE INDEX IF NOT EXISTS "ix_document_receipts_date" ON "doc"."document_receipts" ("date", "id");
            CREATE TABLE IF NOT EXISTS "doc"."document_sale_invoices" (
                "id" uuid NOT NULL,
                "number" varchar(11) NOT NULL,
                "number_period" timestamptz NOT NULL,
                "date" timestamptz NOT NULL,
                "posted" boolean NOT NULL,
                "deletion_mark" boolean NOT NULL,
                "customer" uuid,
                CONSTRAINT "pk_document_sale_invoices" PRIMARY KEY ("id")
            );
            CREATE UNIQUE INDEX IF NOT EXISTS "ux_document_sale_invoices_number" ON "doc"."document_sale_invoices" ("number_period", "number");
            CREATE INDEX IF NOT EXISTS "ix_document_sale_invoices_date" ON "doc"."document_sale_invoices" ("date", "id");
            CREATE TABLE IF NOT EXISTS "doc"."document_payments" (
                "id" uuid NOT NULL,
                "number" varchar(11) NOT NULL,
                "date" timestamptz NOT NULL,
                "posted" boolean NOT NULL,
                "deletion_mark" boolean NOT NULL,
                CONSTRAINT "pk_document_payments" PRIMARY KEY ("id")
            );
            CREATE UNIQUE INDEX IF NOT EXISTS "ux_document_payments_number" ON "doc"."document_payments" ("number");
            CREATE INDEX IF NOT EXISTS "ix_document_payments_date" ON "doc"."document_payments" ("date", "id");
            CREATE TABLE IF NOT EXISTS "doc"."document_adjustments" (
                "id" uuid NOT NULL,
                "date" timestamptz NOT NULL,
                "posted" boolean NOT NULL,
                "deletion_mark" boolean NOT NULL,
                "corrects" uuid,
                "invoice" uuid,
                CONSTRAINT "pk_document_adjustments" PRIMARY KEY ("id")
            );
            CREATE INDEX IF NOT EXISTS "ix_document_adjustments_date" ON "doc"."document_adjustments" ("date", "id");

            """, documents);
    }

    [Fact]
    public void A_store_without_document_kinds_gets_no_schema_of_documents()
    {
        using var store = new InfobaseStore(options => options.WithConnectionString("Host=localhost").Register<Price>());

        Assert.DoesNotContain("\"doc\"", store.Sql.CreateScript());
        Assert.Empty(store.Model.Documents);
    }

    [Fact]
    public void The_registers_which_declare_a_document_kind_are_known_to_the_kind_and_the_kinds_to_the_register()
    {
        using var store = CreateStore();

        Assert.Equal(["document_stock"], store.Model.GetDocument<Receipt>().Registers.Select(register => register.Name).ToArray());
        Assert.Equal(
            ["document_stock", "document_sales", "document_reserves"],
            store.Model.GetDocument<SaleInvoice>().Registers.Select(register => register.Name).ToArray());
        Assert.Equal([typeof(Receipt), typeof(SaleInvoice)], store.Model.Get<DocumentStockMovement>().RecorderTypes);
        Assert.Equal(["document_receipts", "document_sale_invoices"], store.Model.Get<DocumentStockMovement>().Recorders.Select(kind => kind.Name).ToArray());
        Assert.Empty(store.Model.Get<StockMovement>().Recorders);
    }

    [Fact]
    public void A_recorder_which_is_no_document_kind_of_the_store_is_refused_when_the_store_is_built()
    {
        var error = Assert.Throws<InvalidOperationException>(() => new InfobaseStore(options => options
            .WithConnectionString("Host=localhost")
            .Catalog<Partner>()
            .Register<DocumentSale>()));

        Assert.Equal(
            "The recorder 'Infobase.Tests.Samples.SaleInvoice' of the register 'document_sales' is not a document kind of this store. "
            + "Add it with Document<T>() or DocumentFrom().",
            error.Message);
    }

    [Fact]
    public void A_reference_of_a_document_to_a_document_kind_which_is_not_in_the_store_refuses_the_build()
    {
        var error = Assert.Throws<InvalidOperationException>(() => new InfobaseStore(options => options
            .WithConnectionString("Host=localhost")
            .Document<Adjustment>()));

        Assert.Equal(
            "The reference of the requisite 'Corrects' of the document kind 'document_adjustments' is to 'Infobase.Tests.Samples.Receipt', "
            + "which is not a document kind of this store. Add it with Document<T>() or DocumentFrom().",
            error.Message);
    }

    [Fact]
    public void A_reference_of_a_catalog_to_a_document_kind_which_is_not_in_the_store_refuses_the_build()
    {
        var error = Assert.Throws<InvalidOperationException>(() => new InfobaseStore(options => options
            .WithConnectionString("Host=localhost")
            .Catalog<InvoiceLink>()));

        Assert.Equal(
            "The reference of the requisite 'Invoice' of the catalog 'invoice_links' is to 'Infobase.Tests.Samples.SaleInvoice', "
            + "which is not a document kind of this store. Add it with Document<T>() or DocumentFrom().",
            error.Message);
    }

    [Fact]
    public void A_document_is_read_by_its_id_with_its_version()
    {
        using var store = CreateStore();

        var statement = store.Sql.Get<Receipt>(Id);

        Assert.Equal($"""
            SELECT {ReceiptColumns}, {Version}
            FROM "doc"."document_receipts"
            WHERE "id" = @p0
            """, statement.Text);
        Assert.Equal([Id], statement.Parameters.Select(parameter => parameter.Value).ToArray());
    }

    [Fact]
    public void A_document_is_found_by_its_number_in_the_period_of_its_date()
    {
        using var store = CreateStore();

        var statement = store.Sql.FindByNumber<Receipt>("00000000005", March15);

        Assert.Equal($"""
            SELECT {ReceiptColumns}, {Version}
            FROM "doc"."document_receipts"
            WHERE "number" = @p0
                AND "number_period" = {Year(1, 2)}
            ORDER BY "date", "id"
            LIMIT 1
            """, statement.Text);
        Assert.Equal(["00000000005", March15, "UTC"], statement.Parameters.Select(parameter => parameter.Value).ToArray());
    }

    [Fact]
    public void A_document_of_a_kind_whose_numbers_are_unique_across_it_is_found_by_its_number_alone()
    {
        using var store = CreateStore();

        var statement = store.Sql.FindByNumber<Payment>("00000000005", March15);

        Assert.Equal($"""
            SELECT "id", "number", "date", "posted", "deletion_mark", {Version}
            FROM "doc"."document_payments"
            WHERE "number" = @p0
            ORDER BY "date", "id"
            LIMIT 1
            """, statement.Text);
        Assert.Equal(["00000000005"], statement.Parameters.Select(parameter => parameter.Value).ToArray());
    }

    [Fact]
    public void A_number_needs_the_date_where_the_numbers_are_unique_within_a_period_and_a_kind_with_numbers()
    {
        using var store = CreateStore();

        Assert.Equal(
            "The numbers of the document kind 'document_receipts' are unique within the year of the date of the document: give the date of the document to find.",
            Assert.Throws<InvalidOperationException>(() => store.Sql.FindByNumber<Receipt>("00000000005")).Message);
        Assert.Equal(
            "The document kind 'document_adjustments' has no numbers: give it NumberLength to find its documents by number.",
            Assert.Throws<InvalidOperationException>(() => store.Sql.FindByNumber<Adjustment>("5")).Message);
    }

    [Fact]
    public void The_documents_of_a_kind_are_selected_by_a_condition_in_the_order_of_the_date()
    {
        using var store = CreateStore();

        var statement = store.Sql.Select<Receipt>(x => x.Number == "5" && !x.DeletionMark, offset: 40, limit: 20);

        Assert.Equal($"""
            SELECT {ReceiptColumns}, {Version}
            FROM "doc"."document_receipts"
            WHERE (("number" = @p0) AND NOT ("deletion_mark"))
            ORDER BY "date", "id"
            LIMIT @p1
            OFFSET @p2
            """, statement.Text);
        Assert.Equal(new object?[] { "5", 20, 40 }, statement.Parameters.Select(parameter => parameter.Value).ToArray());
        Assert.Equal($"""
            SELECT {ReceiptColumns}, {Version}
            FROM "doc"."document_receipts"
            ORDER BY "date", "id"
            """, store.Sql.Select<Receipt>().Text);
    }

    [Fact]
    public void A_document_is_inserted_with_the_period_of_its_number_cut_from_its_date_and_never_marked()
    {
        using var store = CreateStore();

        var statement = store.Sql.Insert(store.Model.GetDocument<Receipt>(), Document(), posted: false);

        Assert.Equal($"""
            INSERT INTO "doc"."document_receipts" ({ReceiptColumns})
            VALUES
                (@p0, @p1, {Year(2, 5)}, @p2, @p4, false, @p3)
            {Returning}
            """, statement.Text);

        // The date goes as an instant in UTC, and the zone is the one PostgreSQL cuts the period in.
        Assert.Equal([Id, "00000000005", March15, Store, false, "UTC"], statement.Parameters.Select(parameter => parameter.Value).ToArray());
    }

    [Fact]
    public void A_document_of_a_kind_without_periodic_numbers_is_inserted_without_a_period()
    {
        using var store = CreateStore();
        var document = new Payment { Id = Id, Number = "00000000005", Date = March15 };

        Assert.Equal($"""
            INSERT INTO "doc"."document_payments" ("id", "number", "date", "posted", "deletion_mark")
            VALUES
                (@p0, @p1, @p2, @p3, false)
            {Returning}
            """, store.Sql.Insert(store.Model.GetDocument<Payment>(), document, posted: true).Text);
    }

    [Fact]
    public void A_document_is_updated_with_its_number_its_date_and_its_requisites_by_its_version()
    {
        using var store = CreateStore();

        var statement = store.Sql.Update(store.Model.GetDocument<Receipt>(), Document(), posted: null);

        Assert.Equal($"""
            UPDATE "doc"."document_receipts" AS "stored"
            SET "number" = @p0, "number_period" = {Year(1, 3)}, "date" = @p1, "store" = @p2
            WHERE "stored"."id" = @p4
              AND ("stored"."xmin"::text)::bigint = @p5
            {Returning}
            """, statement.Text);
        Assert.Equal([Id, Read], statement.Parameters.Skip(4).Select(parameter => parameter.Value).ToArray());
    }

    [Fact]
    public void An_update_of_a_document_leaves_its_mark_alone_and_its_posted_flag_unless_the_write_says_what_it_becomes()
    {
        using var store = CreateStore();
        var kind = store.Model.GetDocument<Receipt>();
        var document = Document();
        document.DeletionMark = true;
        document.Posted = true;

        Assert.Contains("\"date\" = @p1, \"posted\" = @p3, \"store\" = @p2", store.Sql.Update(kind, document, posted: true).Text);
        Assert.Contains("\"date\" = @p1, \"posted\" = @p3, \"store\" = @p2", store.Sql.Update(kind, document, posted: false).Text);
        var untouched = store.Sql.Update(kind, document, posted: null).Text;
        Assert.Contains("\"date\" = @p1, \"store\" = @p2", untouched);
        Assert.DoesNotContain("\"posted\" =", untouched);
        Assert.DoesNotContain("\"deletion_mark\" =", untouched);
    }

    [Fact]
    public void Where_the_store_checks_references_an_insert_and_an_update_check_that_every_reference_names_a_stored_element()
    {
        using var checking = CreateStore(checkReferences: true);
        using var plain = CreateStore();
        var kind = checking.Model.GetDocument<Receipt>();
        var document = Document();

        Assert.Equal($"""
            INSERT INTO "doc"."document_receipts" ({ReceiptColumns})
            SELECT @p0, @p1, {Year(2, 5)}, @p2, @p4, false, @p3
            WHERE (@p3::uuid = {NoElement} OR EXISTS (SELECT 1 FROM "cat"."warehouses" WHERE "id" = @p3::uuid))
            {Returning}
            """, checking.Sql.Insert(kind, document, posted: false).Text);
        Assert.Contains(
            $"  AND (@p2::uuid = {NoElement} OR EXISTS (SELECT 1 FROM \"cat\".\"warehouses\" WHERE \"id\" = @p2::uuid))",
            checking.Sql.Update(kind, document, posted: null).Text);
        Assert.DoesNotContain("EXISTS", plain.Sql.Insert(plain.Model.GetDocument<Receipt>(), document, posted: false).Text);
    }

    [Fact]
    public void The_flags_of_a_refused_write_of_a_document_say_whether_it_is_stored_and_whether_its_references_are()
    {
        using var store = CreateStore(checkReferences: true);

        Assert.Equal(
            $"SELECT EXISTS (SELECT 1 FROM \"doc\".\"document_receipts\" WHERE \"id\" = @p0) AS \"stored\", "
            + $"EXISTS (SELECT 1 FROM \"doc\".\"document_receipts\" WHERE \"id\" = @p0 AND {RowVersion} = @p1) AS \"unchanged\", "
            + $"(@p2::uuid = {NoElement} OR EXISTS (SELECT 1 FROM \"cat\".\"warehouses\" WHERE \"id\" = @p2::uuid)) AS \"store_exists\"",
            store.Sql.Refusals(store.Model.GetDocument<Receipt>(), Document()).Text);
        Assert.Equal(
            $"SELECT EXISTS (SELECT 1 FROM \"doc\".\"document_payments\" WHERE \"id\" = @p0) AS \"stored\", "
            + $"EXISTS (SELECT 1 FROM \"doc\".\"document_payments\" WHERE \"id\" = @p0 AND {RowVersion} = @p1) AS \"unchanged\"",
            store.Sql.RowRefusals(store.Model.GetDocument<Payment>(), Id, Read).Text);
        Assert.Equal(
            "SELECT EXISTS (SELECT 1 FROM \"doc\".\"document_payments\" WHERE \"id\" = @p0) AS \"stored\"",
            store.Sql.RowRefusals(store.Model.GetDocument<Payment>(), Id).Text);
    }

    [Fact]
    public void A_document_is_deleted_unposted_and_marked_by_its_id()
    {
        using var store = CreateStore();
        var receipts = store.Model.GetDocument<Receipt>();

        Assert.Equal($"DELETE FROM \"doc\".\"document_receipts\" WHERE \"id\" = @p0 AND {RowVersion} = @p1", store.Sql.Delete(receipts, Id, Read).Text);
        Assert.Equal("DELETE FROM \"doc\".\"document_receipts\" WHERE \"id\" = @p0", store.Sql.Delete(receipts, Id).Text);
        Assert.Equal(
            $"UPDATE \"doc\".\"document_receipts\" SET \"posted\" = @p0\nWHERE \"id\" = @p1 AND {RowVersion} = @p2",
            store.Sql.SetPosted(receipts, Id, posted: false, Read).Text);
        Assert.Equal(
            $"UPDATE \"doc\".\"document_receipts\" SET \"deletion_mark\" = @p0, \"posted\" = false\nWHERE \"id\" = @p1 AND {RowVersion} = @p2",
            store.Sql.SetDeletionMark(receipts, Id, mark: true, Read).Text);
        Assert.Equal(
            "UPDATE \"doc\".\"document_receipts\" SET \"deletion_mark\" = @p0\nWHERE \"id\" = @p1",
            store.Sql.SetDeletionMark(receipts, Id, mark: false).Text);
    }

    [Fact]
    public void A_recorder_is_looked_for_among_the_document_kinds_the_register_declares()
    {
        using var store = CreateStore();

        Assert.Equal(
            "SELECT EXISTS (SELECT 1 FROM \"doc\".\"document_receipts\" WHERE \"id\" = @p0) OR EXISTS (SELECT 1 FROM \"doc\".\"document_sale_invoices\" WHERE \"id\" = @p0)",
            store.Sql.RecorderIsStored(store.Model.Get<DocumentStockMovement>(), Id).Text);
        Assert.Equal(
            "The register 'stock' declares no document kind: a set of it takes any recorder.",
            Assert.Throws<InvalidOperationException>(() => store.Sql.RecorderIsStored(store.Model.Get<StockMovement>(), Id)).Message);
    }

    [Fact]
    public void What_refers_to_a_document_is_what_holds_its_id_in_a_reference_and_the_records_it_is_the_recorder_of()
    {
        using var store = CreateStore();

        var receipt = store.Sql.UsedBy<Receipt>(Id);
        Assert.Equal($"""
            SELECT "use"."is_register", "use"."name", "use"."field", "use"."count"
            FROM (
                SELECT false AS "is_register", 'document_adjustments' AS "name", 'Corrects' AS "field", count(*) AS "count"
                FROM "doc"."document_adjustments" "stored" WHERE "stored"."corrects" = @p0
                UNION ALL
                SELECT true AS "is_register", 'document_stock' AS "name", 'Recorder' AS "field", count(*) AS "count"
                FROM "reg"."document_stock" "stored" WHERE "stored"."recorder" = @p0
            ) AS "use"
            WHERE @p0 <> {NoElement} AND "use"."count" > 0
            ORDER BY "use"."name", "use"."is_register", "use"."field"
            """, receipt.Text);
        Assert.Equal([Id], receipt.Parameters.Select(parameter => parameter.Value).ToArray());

        // Every register the kind is a recorder of holds its id, under the name of the recorder rather than of a property of the record class.
        Assert.Equal(
            [("document_adjustments", "Invoice"), ("document_stock", "Recorder"), ("document_sales", "Recorder"), ("document_reserves", "Recorder")],
            Regex.Matches(store.Sql.UsedBy<SaleInvoice>(Id).Text, "'([a-z_]+)' AS \"name\", '([A-Za-z]+)' AS \"field\"")
                .Select(match => (match.Groups[1].Value, match.Groups[2].Value)).ToArray());
        Assert.Equal($"""
            SELECT "use"."is_register", "use"."name", "use"."field", "use"."count"
            FROM (
                SELECT false AS "is_register", '' AS "name", '' AS "field", 0::bigint AS "count" WHERE false
            ) AS "use"
            WHERE @p0 <> {NoElement} AND "use"."count" > 0
            ORDER BY "use"."name", "use"."is_register", "use"."field"
            """, store.Sql.UsedBy<Payment>(Id).Text);
    }

    [Fact]
    public void A_number_series_is_locked_by_the_period_of_the_date_cut_by_postgresql()
    {
        using var store = CreateStore();

        var locked = store.Sql.LockNumberSeries(store.Model.GetDocument<Receipt>(), March15);
        Assert.Equal(
            $"SELECT pg_advisory_xact_lock(hashtextextended('doc.document_receipts|' || extract(epoch FROM {Year(0, 1)})::text, 0))",
            locked.Text);
        Assert.Equal([March15, "UTC"], locked.Parameters.Select(parameter => parameter.Value).ToArray());
        Assert.Equal("SELECT pg_advisory_xact_lock(hashtextextended('doc.document_payments', 0))", store.Sql.LockNumberSeries(store.Model.GetDocument<Payment>(), March15).Text);
    }

    [Fact]
    public void The_greatest_number_is_read_in_the_period_of_the_date_from_the_top_of_the_room_a_prefix_leaves()
    {
        using var store = CreateStore();
        var receipts = store.Model.GetDocument<Receipt>();

        var greatest = store.Sql.GreatestNumbers(receipts, "AB", March15);
        Assert.Equal($"""
            SELECT "stored"."number"
            FROM "doc"."document_receipts" "stored"
            WHERE "stored"."number_period" = {Year(0, 1)}
              AND "stored"."number" >= @p2 || repeat('0', 11 - char_length(@p2))
              AND "stored"."number" <= @p2 || repeat('9', 11 - char_length(@p2))
            ORDER BY "stored"."number" DESC
            LIMIT 1
            """, greatest.Text);
        Assert.Equal([March15, "UTC", "AB"], greatest.Parameters.Select(parameter => parameter.Value).ToArray());

        Assert.Equal($"""
            SELECT "stored"."number"
            FROM "doc"."document_receipts" "stored"
            WHERE "stored"."number_period" = {Year(0, 1)}
              AND "stored"."number" >= @p2 || repeat('0', 11 - char_length(@p2))
              AND "stored"."number" <= @p2 || repeat('9', 11 - char_length(@p2))
              AND char_length("stored"."number") = 11
              AND left("stored"."number", char_length(@p2)) = @p2
              AND substring("stored"."number" from char_length(@p2) + 1) ~ '^[0-9]+$'
            ORDER BY "stored"."number" DESC
            LIMIT 1
            """, store.Sql.GreatestExactNumbers(receipts, string.Empty, March15).Text);
        Assert.DoesNotContain("number_period", store.Sql.GreatestNumbers(store.Model.GetDocument<Payment>(), string.Empty, March15).Text);
    }

    [Fact]
    public async Task A_document_without_a_date_or_without_a_version_is_refused_before_the_database_is_touched()
    {
        using var store = CreateStore();
        await using var session = Session(store);

        // The id comes before the refusal: the application can refer to the document right away, whatever becomes of the write.
        var undated = new Receipt();
        var unidentified = new Receipt { Date = March15 };
        var unversioned = new Receipt { Id = Id, Date = March15 };
        var unnumbered = new Receipt { Id = Id, Version = Read, Date = March15 };
        // The arguments of an assertion are read before the write runs: the message is compared after it.
        var undatedError = await Assert.ThrowsAsync<InvalidOperationException>(() => session.InsertAsync(undated, Ct));
        Assert.Equal($"The document '{undated.Id}' of the document kind 'document_receipts' has no date: every document has one.", undatedError.Message);
        Assert.Equal(
            "The document of the document kind 'document_receipts' has no id: an update writes a stored document. Set its Id, or insert it.",
            (await Assert.ThrowsAsync<InvalidOperationException>(() => session.UpdateAsync(unidentified, Ct))).Message);
        Assert.Equal(
            $"The document '{Id}' of the document kind 'document_receipts' has no version: an update writes a document as it was read. "
            + "Read it first, change it, then write it.",
            (await Assert.ThrowsAsync<InvalidOperationException>(() => session.UpdateAsync(unversioned, Ct))).Message);
        Assert.Equal(
            $"The document kind 'document_receipts' has numbers, and the number of the document '{unnumbered.Id}' is empty: every document of a document kind with numbers has one.",
            (await Assert.ThrowsAsync<InvalidOperationException>(() => session.UpdateAsync(unnumbered, Ct))).Message);
    }

    [Fact]
    public void A_class_which_is_neither_a_catalog_nor_a_document_kind_is_refused_by_the_readers()
    {
        using var store = CreateStore();

        Assert.Equal(
            "'Infobase.Tests.Samples.Country' is not a catalog of this store, nor a document kind. Add it with Catalog<T>() or Document<T>().",
            Assert.Throws<InvalidOperationException>(() => store.Sql.Get<Country>(Id)).Message);
        Assert.Contains("is not a catalog of this store", Assert.Throws<InvalidOperationException>(() => store.Sql.UsedBy<Country>(Id)).Message);
        Assert.Contains("is not a document kind of this store", Assert.Throws<InvalidOperationException>(() => store.Model.GetDocument(typeof(Nomenclature))).Message);
        Assert.Contains("is not a catalog of this store", Assert.Throws<InvalidOperationException>(() => store.Model.GetCatalog(typeof(Receipt))).Message);
    }

    // A catalog whose requisite refers to a document of a document kind, for the check the model makes of it.
    [Catalog("invoice_links")]
    private sealed class InvoiceLink : CatalogElement
    {
        [Requisite]
        public Ref<SaleInvoice>? Invoice { get; set; }
    }
}
