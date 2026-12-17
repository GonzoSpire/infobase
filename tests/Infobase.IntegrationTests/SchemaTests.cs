using Npgsql;
using Infobase.IntegrationTests.Support;
using Xunit;

namespace Infobase.IntegrationTests;

[Collection(PostgresFixture.CollectionName)]
public sealed class SchemaTests(PostgresFixture fixture)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task EnsureCreated_creates_every_table_and_runs_again()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore();
        await using var session = await store.OpenSessionAsync(Ct);

        await store.EnsureCreatedAsync(Ct);
        await store.EnsureCreatedAsync(Ct);

        var tables = await session.QueryAsync<TableNameRow>(
            new SqlStatement("SELECT table_name FROM information_schema.tables WHERE table_schema = 'reg' ORDER BY table_name", []), Ct);

        Assert.Equal(
            new[]
            {
                "batch_stock", "batch_stock_totals", "dealer_stock", "dealer_stock_totals", "discounts", "document_prices", "document_reserves",
                "document_sales", "document_stock", "document_stock_totals", "monthly_stock", "monthly_stock_totals", "partner_stock", "partner_stock_totals",
                "prices", "rates", "sales", "settings", "stock", "stock_reserves", "till", "till_totals",
            },
            tables.Select(table => table.TableName).ToArray());
    }

    [Fact]
    public async Task The_tables_have_their_primary_keys_and_their_indexes()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore();
        await using var session = await store.OpenSessionAsync(Ct);

        var indexes = await session.QueryAsync<IndexRow>(new SqlStatement("""
            SELECT indexname AS index_name FROM pg_indexes
            WHERE schemaname = 'reg' AND (indexname LIKE 'pk\_%' OR indexname LIKE 'ix\_%')
            ORDER BY indexname
            """, []), Ct);

        Assert.Equal(
            new[]
            {
                "ix_batch_stock_dims", "ix_batch_stock_period", "ix_dealer_stock_dims", "ix_dealer_stock_period", "ix_discounts_dims",
                "ix_document_prices_dims", "ix_document_reserves_dims", "ix_document_sales_dims", "ix_document_stock_dims", "ix_document_stock_period",
                "ix_monthly_stock_dims", "ix_monthly_stock_period", "ix_partner_stock_dims", "ix_partner_stock_period",
                "ix_prices_dims", "ix_rates_dims", "ix_sales_dims", "ix_stock_dims", "ix_till_period", "pk_batch_stock", "pk_batch_stock_totals",
                "pk_dealer_stock", "pk_dealer_stock_totals", "pk_discounts", "pk_document_prices", "pk_document_reserves", "pk_document_sales",
                "pk_document_stock", "pk_document_stock_totals", "pk_monthly_stock",
                "pk_monthly_stock_totals", "pk_partner_stock", "pk_partner_stock_totals", "pk_prices", "pk_rates", "pk_sales",
                "pk_settings", "pk_stock", "pk_stock_reserves", "pk_till", "pk_till_totals",
            },
            indexes.Select(index => index.IndexName).ToArray());
    }

    [Fact]
    public async Task EnsureCreated_creates_every_table_of_the_catalogs_and_runs_again()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore();
        await using var session = await store.OpenSessionAsync(Ct);

        await store.EnsureCreatedAsync(Ct);
        await store.EnsureCreatedAsync(Ct);

        var tables = await session.QueryAsync<TableNameRow>(OverTheCatalogsOf(store, """
            SELECT table_name FROM information_schema.tables
            WHERE table_schema = 'cat' AND table_name = ANY(@p0)
            ORDER BY table_name
            """), Ct);

        Assert.Equal(
            new[]
            {
                "categories", "contracts", "countries", "currencies", "deals", "divisions", "jobs", "nomenclature", "offers", "packages", "partners",
                "projects", "units", "vehicles", "warehouses", "wheels",
            },
            tables.Select(table => table.TableName).ToArray());
    }

    [Fact]
    public async Task The_tables_of_the_catalogs_have_their_primary_keys_and_their_indexes()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore();
        await using var session = await store.OpenSessionAsync(Ct);

        var indexes = await session.QueryAsync<IndexRow>(OverTheCatalogsOf(store, """
            SELECT indexname AS index_name FROM pg_indexes
            WHERE schemaname = 'cat' AND tablename = ANY(@p0)
              AND (indexname LIKE 'pk\_%' OR indexname LIKE 'ix\_%' OR indexname LIKE 'ux\_%')
            ORDER BY indexname
            """), Ct);

        Assert.Equal(
            new[]
            {
                "ix_categories_parent", "ix_contracts_owner", "ix_contracts_parent", "ix_divisions_parent", "ix_jobs_parent", "ix_nomenclature_parent",
                "ix_packages_owner", "ix_projects_parent", "ix_units_owner", "ix_wheels_owner", "pk_categories", "pk_contracts", "pk_countries",
                "pk_currencies", "pk_deals", "pk_divisions", "pk_jobs", "pk_nomenclature", "pk_offers", "pk_packages", "pk_partners", "pk_projects",
                "pk_units", "pk_vehicles", "pk_warehouses", "pk_wheels", "ux_categories_code", "ux_categories_predef", "ux_contracts_code",
                "ux_currencies_code", "ux_currencies_predef", "ux_deals_code", "ux_divisions_code", "ux_jobs_code", "ux_nomenclature_code",
                "ux_offers_code", "ux_partners_code", "ux_projects_code", "ux_units_code", "ux_vehicles_code", "ux_vehicles_predef",
                "ux_warehouses_code", "ux_wheels_code", "ux_wheels_predef",
            },
            indexes.Select(index => index.IndexName).ToArray());
    }

    [Fact]
    public async Task The_unique_indexes_of_the_catalogs_are_partial_alone_where_a_row_may_have_no_code_or_no_name()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore();
        await using var session = await store.OpenSessionAsync(Ct);

        // The database tells which indexes are unique and which stand on a part of the rows alone: the names of the indexes say neither.
        var uniques = await session.QueryAsync<UniqueIndexRow>(OverTheCatalogsOf(store, """
            SELECT c.relname AS index_name,
                   (SELECT string_agg(pg_get_indexdef(i.indexrelid, k, true), ', ' ORDER BY k)
                    FROM generate_series(1, i.indnkeyatts) AS k) AS columns,
                   pg_get_expr(i.indpred, i.indrelid) AS predicate
            FROM pg_index i
            JOIN pg_class c ON c.oid = i.indexrelid
            JOIN pg_class t ON t.oid = i.indrelid
            JOIN pg_namespace n ON n.oid = t.relnamespace
            WHERE n.nspname = 'cat' AND t.relname = ANY(@p0) AND i.indisunique AND NOT i.indisprimary
            ORDER BY c.relname
            """), Ct);

        Assert.Equal(
            new[]
            {
                ("ux_categories_code", "code", "(code IS NOT NULL)"),
                ("ux_categories_predef", "predefined", "(predefined IS NOT NULL)"),
                ("ux_contracts_code", "owner, code", "(code IS NOT NULL)"),
                ("ux_currencies_code", "code", null),
                ("ux_currencies_predef", "predefined", "(predefined IS NOT NULL)"),
                ("ux_deals_code", "code", null),
                ("ux_divisions_code", "code", "(code IS NOT NULL)"),
                ("ux_jobs_code", "parent, code", null),
                ("ux_nomenclature_code", "code", "(code IS NOT NULL)"),
                ("ux_offers_code", "code", null),
                ("ux_partners_code", "code", null),
                ("ux_projects_code", "parent, code", null),
                ("ux_units_code", "owner, code", null),
                ("ux_vehicles_code", "code", null),
                ("ux_vehicles_predef", "predefined", "(predefined IS NOT NULL)"),
                ("ux_warehouses_code", "code", null),
                ("ux_wheels_code", "owner, code", null),
                ("ux_wheels_predef", "predefined", "(predefined IS NOT NULL)"),
            },
            uniques.Select(index => (index.IndexName, index.Columns, index.Predicate)).ToArray());
    }

    // Other tests leave the tables of the catalogs of their own in the schema: a test of the catalogs reads the tables of its store alone.
    private static SqlStatement OverTheCatalogsOf(InfobaseStore store, string sql) =>
        new(sql, [new NpgsqlParameter("@p0", store.Model.Catalogs.Select(catalog => catalog.Name).ToArray())]);

    // A test of the document kinds reads the tables of its store alone, as one of the catalogs does.
    private static SqlStatement OverTheDocumentKindsOf(InfobaseStore store, string sql) =>
        new(sql, [new NpgsqlParameter("@p0", store.Model.Documents.Select(kind => kind.Name).ToArray())]);

    [Fact]
    public async Task EnsureCreated_creates_every_table_of_the_document_kinds_and_runs_again()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore();
        await using var session = await store.OpenSessionAsync(Ct);

        await store.EnsureCreatedAsync(Ct);
        await store.EnsureCreatedAsync(Ct);

        var tables = await session.QueryAsync<TableNameRow>(OverTheDocumentKindsOf(store, """
            SELECT table_name FROM information_schema.tables
            WHERE table_schema = 'doc' AND table_name = ANY(@p0)
            ORDER BY table_name
            """), Ct);
        var indexes = await session.QueryAsync<IndexRow>(OverTheDocumentKindsOf(store, """
            SELECT indexname AS index_name FROM pg_indexes
            WHERE schemaname = 'doc' AND tablename = ANY(@p0)
              AND (indexname LIKE 'pk\_%' OR indexname LIKE 'ix\_%' OR indexname LIKE 'ux\_%')
            ORDER BY indexname
            """), Ct);

        Assert.Equal(["document_adjustments", "document_payments", "document_receipts", "document_sale_invoices"], tables.Select(table => table.TableName).ToArray());
        Assert.Equal(
            new[]
            {
                "ix_document_adjustments_date", "ix_document_payments_date", "ix_document_receipts_date", "ix_document_sale_invoices_date", "pk_document_adjustments", "pk_document_payments", "pk_document_receipts",
                "pk_document_sale_invoices", "ux_document_payments_number", "ux_document_receipts_number", "ux_document_sale_invoices_number",
            },
            indexes.Select(index => index.IndexName).ToArray());
    }

    [Fact]
    public async Task The_numbers_of_the_documents_are_unique_within_the_period_of_their_date_and_the_date_of_the_documents_is_an_instant()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore();
        await using var session = await store.OpenSessionAsync(Ct);

        await store.EnsureCreatedAsync(Ct);

        // The database tells which columns an index stands on: the period of the number comes before the number where the numbers are unique within it.
        var uniques = await session.QueryAsync<UniqueIndexRow>(OverTheDocumentKindsOf(store, """
            SELECT c.relname AS index_name,
                   (SELECT string_agg(pg_get_indexdef(i.indexrelid, k, true), ', ' ORDER BY k)
                    FROM generate_series(1, i.indnkeyatts) AS k) AS columns
            FROM pg_index i
            JOIN pg_class c ON c.oid = i.indexrelid
            JOIN pg_class t ON t.oid = i.indrelid
            JOIN pg_namespace n ON n.oid = t.relnamespace
            WHERE n.nspname = 'doc' AND t.relname = ANY(@p0) AND i.indisunique AND NOT i.indisprimary
            ORDER BY c.relname
            """), Ct);
        var columns = await session.QueryAsync<ColumnRow>(OverTheDocumentKindsOf(store, """
            SELECT table_name, column_name, data_type, is_nullable AS nullable
            FROM information_schema.columns
            WHERE table_schema = 'doc' AND table_name = 'document_receipts' AND column_name IN ('date', 'number_period', 'number', 'posted')
            ORDER BY ordinal_position
            """), Ct);

        Assert.Equal(
            [("ux_document_payments_number", "number"), ("ux_document_receipts_number", "number_period, number"), ("ux_document_sale_invoices_number", "number_period, number")],
            uniques.Select(index => (index.IndexName, index.Columns)).ToArray());
        Assert.Equal(
            [("document_receipts", "number", "character varying", "NO"), ("document_receipts", "number_period", "timestamp with time zone", "NO"),
             ("document_receipts", "date", "timestamp with time zone", "NO"), ("document_receipts", "posted", "boolean", "NO")],
            columns.Select(column => (column.TableName, column.ColumnName, column.DataType, column.Nullable)).ToArray());
    }

    public sealed class TableNameRow
    {
        public string TableName { get; set; } = string.Empty;
    }

    public sealed class IndexRow
    {
        public string IndexName { get; set; } = string.Empty;
    }

    public sealed class UniqueIndexRow
    {
        public string IndexName { get; set; } = string.Empty;

        public string Columns { get; set; } = string.Empty;

        public string? Predicate { get; set; }
    }

    public sealed class ColumnRow
    {
        public string TableName { get; set; } = string.Empty;

        public string ColumnName { get; set; } = string.Empty;

        public string DataType { get; set; } = string.Empty;

        public string Nullable { get; set; } = string.Empty;
    }
}
