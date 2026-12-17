using Infobase.Catalogs;
using Infobase.Documents;
using Infobase.Registers;
using Infobase.Tests.Samples;
using Npgsql;

namespace Infobase.Tests;

public sealed class TenancyTests
{
    private const string Tenant = "NULLIF(current_setting('infobase.tenant_id', true), '')::uuid";

    private static readonly Guid Id = Guid.Parse("11111111-1111-1111-1111-111111111111");

    private static readonly DateTimeOffset NoonMarch15 = new(2026, 3, 15, 12, 0, 0, TimeSpan.Zero);

    private static readonly DateTimeOffset March1 = new(2026, 3, 1, 0, 0, 0, TimeSpan.Zero);

    private static readonly DateTimeOffset April1 = new(2026, 4, 1, 0, 0, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static InfobaseStore CreateStore() => new(options => options
        .WithConnectionString("Host=localhost")
        .WithTenancy()
        .Register<TenantPrice>()
        .Register<TenantStockMovement>()
        .Catalog<TenantNomenclature>()
        .Catalog<Currency>());

    [Fact]
    public void Every_table_and_index_starts_with_the_tenant_and_every_table_is_secured()
    {
        using var store = new InfobaseStore(options => options
            .WithConnectionString("Host=localhost")
            .WithTenancy()
            .Register<TenantPrice>()
            .Register<TenantStockMovement>()
            .Catalog<Nomenclature>()
            .Catalog<Unit>());

        Assert.Equal(
            """
            CREATE SCHEMA IF NOT EXISTS "reg";
            CREATE TABLE IF NOT EXISTS "reg"."tenant_prices" (
                "tenant_id" uuid NOT NULL,
                "period" timestamptz NOT NULL,
                "nomenclature" uuid NOT NULL,
                "price_type" text NOT NULL,
                "value" numeric,
                CONSTRAINT "pk_tenant_prices" PRIMARY KEY ("tenant_id", "period", "nomenclature", "price_type")
            );
            CREATE INDEX IF NOT EXISTS "ix_tenant_prices_dims" ON "reg"."tenant_prices" ("tenant_id", "nomenclature", "price_type", "period");

            """ + Security("reg", "tenant_prices")
            + """
            CREATE TABLE IF NOT EXISTS "reg"."tenant_stock" (
                "tenant_id" uuid NOT NULL,
                "period" timestamptz NOT NULL,
                "recorder" uuid NOT NULL,
                "line_number" integer NOT NULL,
                "movement" smallint NOT NULL,
                "store" text,
                "quantity" numeric,
                CONSTRAINT "pk_tenant_stock" PRIMARY KEY ("tenant_id", "recorder", "line_number")
            );
            CREATE INDEX IF NOT EXISTS "ix_tenant_stock_dims" ON "reg"."tenant_stock" ("tenant_id", "store", "period");
            CREATE TABLE IF NOT EXISTS "reg"."tenant_stock_totals" (
                "tenant_id" uuid NOT NULL,
                "period" timestamptz NOT NULL,
                "store" text NOT NULL,
                "quantity" numeric NOT NULL,
                CONSTRAINT "pk_tenant_stock_totals" PRIMARY KEY ("tenant_id", "period", "store")
            );
            CREATE INDEX IF NOT EXISTS "ix_tenant_stock_period" ON "reg"."tenant_stock" ("tenant_id", "period");

            """ + Security("reg", "tenant_stock") + Security("reg", "tenant_stock_totals")
            + """
            CREATE SCHEMA IF NOT EXISTS "cat";
            CREATE TABLE IF NOT EXISTS "cat"."nomenclature" (
                "tenant_id" uuid NOT NULL,
                "id" uuid NOT NULL,
                "code" varchar(11),
                "description" varchar(150),
                "parent" uuid,
                "is_group" boolean NOT NULL,
                "deletion_mark" boolean NOT NULL,
                "predefined" text,
                "article" text,
                "default_unit" uuid,
                "service" boolean,
                CONSTRAINT "pk_nomenclature" PRIMARY KEY ("tenant_id", "id")
            );
            CREATE INDEX IF NOT EXISTS "ix_nomenclature_parent" ON "cat"."nomenclature" ("tenant_id", "parent");
            CREATE UNIQUE INDEX IF NOT EXISTS "ux_nomenclature_code" ON "cat"."nomenclature" ("tenant_id", "code") NULLS NOT DISTINCT WHERE "code" IS NOT NULL;

            """ + Security("cat", "nomenclature")
            + """
            CREATE TABLE IF NOT EXISTS "cat"."units" (
                "tenant_id" uuid NOT NULL,
                "id" uuid NOT NULL,
                "code" varchar(5),
                "description" varchar(150),
                "owner" uuid,
                "deletion_mark" boolean NOT NULL,
                "predefined" text,
                "factor" numeric,
                CONSTRAINT "pk_units" PRIMARY KEY ("tenant_id", "id")
            );
            CREATE INDEX IF NOT EXISTS "ix_units_owner" ON "cat"."units" ("tenant_id", "owner");
            CREATE UNIQUE INDEX IF NOT EXISTS "ux_units_code" ON "cat"."units" ("tenant_id", "owner", "code") NULLS NOT DISTINCT;

            """ + Security("cat", "units"),
            store.Sql.CreateScript());
    }

    [Fact]
    public void The_column_and_the_setting_have_the_names_given()
    {
        using var store = new InfobaseStore(options => options
            .WithConnectionString("Host=localhost")
            .WithTenancy("customer", "app.customer_id")
            .Register<Setting>());

        Assert.Contains("\"customer\" uuid NOT NULL", store.Sql.CreateScript());
        Assert.Contains(
            "USING (\"customer\" = NULLIF(current_setting('app.customer_id', true), '')::uuid)",
            store.Sql.CreateScript());
        Assert.Equal(new[] { "customer", "key" }, store.Model.Get<Setting>().KeyColumns);
    }

    [Fact]
    public void The_index_of_the_names_of_the_predefined_elements_starts_with_the_tenant()
    {
        using var store = CreateStore();

        Assert.Contains(
            "CREATE UNIQUE INDEX IF NOT EXISTS \"ux_currencies_predef\" ON \"cat\".\"currencies\" (\"tenant_id\", \"predefined\") WHERE \"predefined\" IS NOT NULL;",
            store.Sql.CreateScript());
    }

    [Fact]
    public void Every_key_of_a_register_starts_with_the_tenant()
    {
        using var store = CreateStore();

        Assert.Equal(new[] { "tenant_id", "period", "nomenclature", "price_type" }, store.Model.Get<TenantPrice>().KeyColumns);
        Assert.Equal(new[] { "tenant_id", "recorder", "line_number" }, store.Model.Get<TenantStockMovement>().KeyColumns);
    }

    [Fact]
    public void A_store_that_keeps_no_tenant_keeps_its_keys()
    {
        using var store = new InfobaseStore(options => options
            .WithConnectionString("Host=localhost")
            .Register<TenantPrice>());

        Assert.Null(store.Tenancy);
        Assert.Equal(new[] { "period", "nomenclature", "price_type" }, store.Model.Get<TenantPrice>().KeyColumns);
    }

    [Theory]
    [InlineData("Owner")]
    [InlineData("owner")]
    [InlineData("version")]
    [InlineData("predefined")]
    [InlineData("number")]
    [InlineData("number_period")]
    [InlineData("date")]
    [InlineData("posted")]
    [InlineData("")]
    public void A_column_of_the_tenant_that_a_table_cannot_take_is_rejected(string column)
    {
        var error = Assert.Throws<InvalidOperationException>(() => new InfobaseStore(options => options
            .WithConnectionString("Host=localhost")
            .WithTenancy(column: column)
            .Register<Setting>()));

        Assert.Contains($"The column of the tenant '{column}'", error.Message);
    }

    [Theory]
    [InlineData("TenantId")]
    [InlineData("tenant id")]
    [InlineData("")]
    public void A_setting_that_is_not_a_name_PostgreSQL_takes_is_rejected(string setting)
    {
        var error = Assert.Throws<InvalidOperationException>(() => new InfobaseStore(options => options
            .WithConnectionString("Host=localhost")
            .WithTenancy(setting: setting)
            .Register<Setting>()));

        Assert.Contains($"The setting of the tenant '{setting}'", error.Message);
    }

    [Fact]
    public void A_field_in_the_column_of_the_tenant_is_rejected()
    {
        var ofRegister = Assert.Throws<InvalidOperationException>(() => new InfobaseStore(options => options
            .WithConnectionString("Host=localhost")
            .WithTenancy()
            .Register<DimensionInColumnOfTenant>()));
        var ofCatalog = Assert.Throws<InvalidOperationException>(() => new InfobaseStore(options => options
            .WithConnectionString("Host=localhost")
            .WithTenancy()
            .Catalog<RequisiteInColumnOfTenant>()));

        Assert.Contains(
            $"The field 'Customer' of '{typeof(DimensionInColumnOfTenant).FullName}' maps to the column 'tenant_id', which is the tenant of the store",
            ofRegister.Message);
        Assert.Contains(
            $"The field 'Customer' of '{typeof(RequisiteInColumnOfTenant).FullName}' maps to the column 'tenant_id', which is the tenant of the store",
            ofCatalog.Message);
    }

    [Fact]
    public void An_independent_register_replaces_its_record_within_its_tenant_alone()
    {
        using var store = CreateStore();
        var nomenclature = Guid.NewGuid();

        var statement = store.Sql.Insert(
            store.Model.Get<TenantPrice>(),
            [new TenantPrice { Period = NoonMarch15, Nomenclature = nomenclature, PriceType = "retail", Value = 5m }],
            overwrite: true);

        Assert.Equal($"""
            INSERT INTO "reg"."tenant_prices" ("tenant_id", "period", "nomenclature", "price_type", "value")
            VALUES
                ({Tenant}, @p0, @p1, @p2, @p3)
            ON CONFLICT ("tenant_id", "period", "nomenclature", "price_type") DO UPDATE SET "value" = EXCLUDED."value"
            """, statement.Text);
        Assert.Equal(new object?[] { NoonMarch15, nomenclature, "retail", 5m }, statement.Parameters.Select(parameter => parameter.Value).ToArray());
    }

    [Fact]
    public void A_set_of_a_recorder_is_inserted_with_the_tenant_of_the_transaction()
    {
        using var store = CreateStore();

        var statement = store.Sql.Insert(
            store.Model.Get<TenantStockMovement>(),
            [new TenantStockMovement { Period = NoonMarch15, Recorder = Guid.Empty, LineNumber = 1, Movement = MovementType.Income, Store = "main", Quantity = 3m }],
            overwrite: false);

        Assert.Equal($"""
            INSERT INTO "reg"."tenant_stock" ("tenant_id", "period", "recorder", "line_number", "movement", "store", "quantity")
            VALUES
                ({Tenant}, @p0, @p1, @p2, @p3, @p4, @p5)
            """, statement.Text);
    }

    [Fact]
    public void The_totals_of_every_tenant_are_kept_under_their_own_key()
    {
        using var store = CreateStore().WithZone();
        var register = store.Model.Get<TenantStockMovement>();
        TotalsRowChange[] rows = [new(March1, ["main"], [3m])];

        Assert.Equal($"""
            INSERT INTO "reg"."tenant_stock_totals" AS "totals" ("tenant_id", "period", "store", "quantity")
            VALUES
                ({Tenant}, @p0, @p1, @p2)
            ON CONFLICT ("tenant_id", "period", "store") DO UPDATE SET "quantity" = "totals"."quantity" + EXCLUDED."quantity"
            """, store.Sql.InsertTotals(register, rows).Text);

        // What a write brings to zero goes by the key without the tenant: the policy leaves no row of another tenant visible.
        Assert.Equal("""
            DELETE FROM "reg"."tenant_stock_totals"
            WHERE ("period", "store") IN ((@p0, @p1)) AND "period" < @p2 AND ("quantity" = 0)
            """, store.Sql.DeleteZeroTotals(register, rows, April1).Text);

        var opened = store.Sql.OpenTotals(register, March1, April1).Text;
        Assert.Contains("INSERT INTO \"reg\".\"tenant_stock_totals\" (\"tenant_id\", \"period\", \"store\", \"quantity\")", opened);
        Assert.Contains($"SELECT {Tenant}, @p1, \"store\",", opened);
        Assert.Contains("ON CONFLICT (\"tenant_id\", \"period\", \"store\") DO NOTHING", opened);

        var built = store.Sql.BuildTotals(register, DateTimeOffset.MinValue, April1).Text;
        Assert.Contains("INSERT INTO \"reg\".\"tenant_stock_totals\" AS \"totals\" (\"tenant_id\", \"period\", \"store\", \"quantity\")", built);
        Assert.Contains($"SELECT {Tenant}, \"bucket_local\" AT TIME ZONE @p0, \"store\",", built);
        Assert.Contains("ON CONFLICT (\"tenant_id\", \"period\", \"store\") DO UPDATE SET", built);
    }

    [Fact]
    public void An_element_is_inserted_with_the_tenant_of_the_transaction()
    {
        using var store = CreateStore();
        var id = Guid.NewGuid();

        var atRoot = store.Sql.Insert(
            store.Model.GetCatalog<TenantNomenclature>(),
            new TenantNomenclature { Id = id, Code = "00000000001", Description = "Lens" });
        var underGroup = store.Sql.Insert(
            store.Model.GetCatalog<TenantNomenclature>(),
            new TenantNomenclature { Id = Guid.NewGuid(), Code = "00000000002", Description = "Lens 50mm", Parent = id });

        Assert.Equal($"""
            INSERT INTO "cat"."tenant_nomenclature" ("tenant_id", "id", "code", "description", "parent", "is_group", "deletion_mark")
            VALUES
                ({Tenant}, @p0, @p1, @p2, @p3, @p4, false)
            RETURNING ("xmin"::text)::bigint
            """, atRoot.Text);
        Assert.Contains(
            $"INSERT INTO \"cat\".\"tenant_nomenclature\" (\"tenant_id\", \"id\", \"code\", \"description\", \"parent\", \"is_group\", \"deletion_mark\")\nSELECT {Tenant}, @p0, @p1, @p2, @p3, @p4, false\nWHERE ",
            underGroup.Text);
    }

    [Fact]
    public async Task A_session_without_a_transaction_reads_and_writes_nothing()
    {
        // The session is never connected: a store that keeps tenants refuses before the database is touched.
        await using var store = CreateStore();
        await using var session = await store.OpenSessionAsync(new NpgsqlConnection("Host=localhost"));

        var read = await Assert.ThrowsAsync<InvalidOperationException>(() => session.SelectAsync<TenantNomenclature>(cancellationToken: Ct));
        var written = await Assert.ThrowsAsync<InvalidOperationException>(
            () => session.WriteAsync(
                new RegisterSet<TenantStockMovement>
                {
                    Recorder = Guid.NewGuid(),
                    Period = NoonMarch15,
                    Records = { new TenantStockMovement { Movement = MovementType.Income, Store = "main", Quantity = 3m } },
                },
                Ct));
        var inserted = await Assert.ThrowsAsync<InvalidOperationException>(
            () => session.InsertAsync(new TenantNomenclature { Code = "00000000001" }, Ct));
        var moved = await Assert.ThrowsAsync<InvalidOperationException>(
            () => session.MoveAsync<TenantNomenclature>(Guid.NewGuid(), Guid.NewGuid(), cancellationToken: Ct));
        var predefined = await Assert.ThrowsAsync<InvalidOperationException>(
            () => session.WritePredefinedAsync(Ct));
        var predefinedByName = await Assert.ThrowsAsync<InvalidOperationException>(
            () => session.GetPredefinedAsync<Currency>(nameof(Currency.Usd), Ct));
        var queried = await Assert.ThrowsAsync<InvalidOperationException>(
            () => session.Query<TenantNomenclature>().ToListAsync(Ct));
        var counted = await Assert.ThrowsAsync<InvalidOperationException>(
            () => session.Query<TenantNomenclature>().CountAsync(Ct));

        Assert.All([read, written, inserted, moved, predefined, predefinedByName, queried, counted], error => Assert.Contains(
            "The store keeps tenants and the session has no transaction: open it over the transaction of the caller, "
            + "which sets 'infobase.tenant_id'",
            error.Message));
    }

    [Fact]
    public void The_predefined_elements_a_write_locks_are_those_of_the_tenant_of_the_transaction()
    {
        using var store = new InfobaseStore(options => options
            .WithConnectionString("Host=localhost")
            .WithTenancy("customer_id", "app.customer_id")
            .Catalog<Currency>());
        using var plain = new InfobaseStore(options => options
            .WithConnectionString("Host=localhost")
            .Catalog<Currency>());

        // The tenant comes from the setting of the transaction: the predefined elements of one tenant are not those of another.
        Assert.Equal(
            "SELECT pg_advisory_xact_lock(hashtextextended('cat.currencies|predefined|' "
            + "|| coalesce(NULLIF(current_setting('app.customer_id', true), '')::uuid::text, ''), 0))",
            store.Sql.LockPredefined(store.Model.GetCatalog<Currency>()).Text);
        Assert.Equal(
            "SELECT pg_advisory_xact_lock(hashtextextended('cat.currencies|predefined', 0))",
            plain.Sql.LockPredefined(plain.Model.GetCatalog<Currency>()).Text);
    }

    [Fact]
    public void The_code_series_a_numbered_write_locks_are_those_of_the_tenant_of_the_transaction()
    {
        using var store = new InfobaseStore(options => options
            .WithConnectionString("Host=localhost")
            .WithTenancy("customer_id", "app.customer_id")
            .Catalog<Nomenclature>()
            .Catalog<Unit>()
            .Catalog<TenantNomenclature>());

        // The tenant comes from the setting of the transaction, and the whole catalog is one series in it alone.
        Assert.Equal(
            "SELECT pg_advisory_xact_lock(hashtextextended('cat.tenant_nomenclature|' "
            + "|| coalesce(NULLIF(current_setting('app.customer_id', true), '')::uuid::text, ''), 0))",
            store.Sql.LockSeries(store.Model.GetCatalog<TenantNomenclature>(), []).Text);

        Assert.Equal(
            "SELECT pg_advisory_xact_lock(hashtextextended('cat.units|' "
            + "|| coalesce(NULLIF(current_setting('app.customer_id', true), '')::uuid::text, '') || '|' || \"source\".\"owner\"::text, 0))\n"
            + "FROM unnest(@p0) AS \"source\" (\"owner\")",
            store.Sql.LockSeries(store.Model.GetCatalog<Unit>(), [Guid.NewGuid()]).Text);
    }

    [Fact]
    public void A_document_is_inserted_with_the_tenant_of_the_transaction_and_its_numbers_are_unique_within_a_tenant()
    {
        using var store = new InfobaseStore(options => options
            .WithConnectionString("Host=localhost")
            .WithTenancy("customer_id", "app.customer_id")
            .WithTimeZone(TimeZoneInfo.FindSystemTimeZoneById("UTC"))
            .Document<TenantReceipt>());
        var kind = store.Model.GetDocument<TenantReceipt>();
        var document = new TenantReceipt { Id = Id, Number = "00000000005", Date = NoonMarch15 };

        Assert.Equal(
            """
            CREATE SCHEMA IF NOT EXISTS "reg";
            CREATE SCHEMA IF NOT EXISTS "doc";
            CREATE TABLE IF NOT EXISTS "doc"."tenant_receipts" (
                "customer_id" uuid NOT NULL,
                "id" uuid NOT NULL,
                "number" varchar(11) NOT NULL,
                "number_period" timestamptz NOT NULL,
                "date" timestamptz NOT NULL,
                "posted" boolean NOT NULL,
                "deletion_mark" boolean NOT NULL,
                CONSTRAINT "pk_tenant_receipts" PRIMARY KEY ("customer_id", "id")
            );
            CREATE UNIQUE INDEX IF NOT EXISTS "ux_tenant_receipts_number" ON "doc"."tenant_receipts" ("customer_id", "number_period", "number");
            CREATE INDEX IF NOT EXISTS "ix_tenant_receipts_date" ON "doc"."tenant_receipts" ("customer_id", "date", "id");

            """ + "ALTER TABLE \"doc\".\"tenant_receipts\" ENABLE ROW LEVEL SECURITY;\n"
            + "ALTER TABLE \"doc\".\"tenant_receipts\" FORCE ROW LEVEL SECURITY;\n"
            + "DO $infobase$\nBEGIN\n"
            + "    IF NOT EXISTS (SELECT 1 FROM pg_policies WHERE schemaname = 'doc' AND tablename = 'tenant_receipts' AND policyname = 'tenant') THEN\n"
            + "        CREATE POLICY \"tenant\" ON \"doc\".\"tenant_receipts\""
            + " USING (\"customer_id\" = NULLIF(current_setting('app.customer_id', true), '')::uuid);\n"
            + "    END IF;\nEND\n$infobase$;\n",
            store.Sql.CreateScript());

        Assert.Equal($"""
            INSERT INTO "doc"."tenant_receipts" ("customer_id", "id", "number", "number_period", "date", "posted", "deletion_mark")
            VALUES
                (NULLIF(current_setting('app.customer_id', true), '')::uuid, @p0, @p1, date_trunc('year', @p2 AT TIME ZONE @p4) AT TIME ZONE @p4, @p2, @p3, false)
            RETURNING ("xmin"::text)::bigint
            """, store.Sql.Insert(kind, document, posted: false).Text);

        // The tenant comes from the setting of the transaction: the numbers of one period of one tenant do not wait for those of another.
        Assert.Equal(
            "SELECT pg_advisory_xact_lock(hashtextextended('doc.tenant_receipts|' "
            + "|| extract(epoch FROM date_trunc('year', @p0 AT TIME ZONE @p1) AT TIME ZONE @p1)::text "
            + "|| '|' || coalesce(NULLIF(current_setting('app.customer_id', true), '')::uuid::text, ''), 0))",
            store.Sql.LockNumberSeries(kind, NoonMarch15).Text);
    }

    [Fact]
    public void A_field_of_a_document_in_the_column_of_the_tenant_is_rejected()
    {
        var error = Assert.Throws<InvalidOperationException>(() => new InfobaseStore(options => options
            .WithConnectionString("Host=localhost")
            .WithTenancy()
            .Document<RequisiteInColumnOfTenantDocument>()));

        Assert.Equal(
            $"The field 'Customer' of '{typeof(RequisiteInColumnOfTenantDocument).FullName}' maps to the column 'tenant_id', which is the tenant of the store: "
            + "every key starts with it, and no field is stored in it.",
            error.Message);
    }

    // The row-level security the script writes after a table and its indexes: the policy is created only when no policy of its name is on the table.
    private static string Security(string schema, string table) =>
        $"ALTER TABLE \"{schema}\".\"{table}\" ENABLE ROW LEVEL SECURITY;\n"
        + $"ALTER TABLE \"{schema}\".\"{table}\" FORCE ROW LEVEL SECURITY;\n"
        + "DO $infobase$\n"
        + "BEGIN\n"
        + $"    IF NOT EXISTS (SELECT 1 FROM pg_policies WHERE schemaname = '{schema}' AND tablename = '{table}' AND policyname = 'tenant') THEN\n"
        + $"        CREATE POLICY \"tenant\" ON \"{schema}\".\"{table}\""
        + $" USING (\"tenant_id\" = {Tenant});\n"
        + "    END IF;\n"
        + "END\n"
        + "$infobase$;\n";

    [Fact]
    public void The_references_are_read_and_what_refers_to_an_element_is_read_without_naming_the_tenant()
    {
        using var plain = ReferenceStore(checkReferences: true, tenants: false);
        using var tenanted = ReferenceStore(checkReferences: true, tenants: true);
        var id = Guid.NewGuid();

        // The policy of every table leaves the rows of the other tenants out: a tenant sees its own elements behind a reference, and its own rows that refer.
        Assert.Equal(plain.Sql.UsedBy<Partner>(id).Text, tenanted.Sql.UsedBy<Partner>(id).Text);
        Assert.Equal(
            plain.Sql.MissingReferences(plain.Model.Get<Discount>().Dimensions[0], [id]).Text,
            tenanted.Sql.MissingReferences(tenanted.Model.Get<Discount>().Dimensions[0], [id]).Text);
        Assert.Equal(
            plain.Sql.Refusals(plain.Model.GetCatalog<Deal>(), new Deal { Id = id, Partner = id, Version = 1 }).Text,
            tenanted.Sql.Refusals(tenanted.Model.GetCatalog<Deal>(), new Deal { Id = id, Partner = id, Version = 1 }).Text);
    }

    private static InfobaseStore ReferenceStore(bool checkReferences, bool tenants) => new(options =>
    {
        options.WithConnectionString("Host=localhost")
            .Register<Discount>()
            .Register<PartnerStockMovement>()
            .Catalog<Nomenclature>()
            .Catalog<Partner>()
            .Catalog<Currency>()
            .Catalog<Deal>();

        if (tenants)
        {
            options.WithTenancy();
        }

        if (checkReferences)
        {
            options.WithReferenceChecks();
        }
    });

    [InformationRegister("dimension_in_column_of_tenant")]
    private sealed class DimensionInColumnOfTenant : InformationRecord
    {
        [Dimension(ColumnName = "tenant_id")]
        public Guid Customer { get; set; }
    }

    [Catalog("requisite_in_column_of_tenant")]
    private sealed class RequisiteInColumnOfTenant : CatalogElement
    {
        [Requisite(ColumnName = "tenant_id")]
        public Guid Customer { get; set; }
    }

    [Document("requisite_in_column_of_tenant")]
    private sealed class RequisiteInColumnOfTenantDocument : Document
    {
        [Requisite(ColumnName = "tenant_id")]
        public Guid Customer { get; set; }
    }
}
