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
                "batch_stock", "batch_stock_totals", "dealer_stock", "dealer_stock_totals", "discounts", "document_prices", "monthly_stock",
                "monthly_stock_totals", "partner_stock", "partner_stock_totals", "prices", "rates", "sales", "settings", "stock", "till",
                "till_totals",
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
                "ix_document_prices_dims", "ix_monthly_stock_dims", "ix_monthly_stock_period", "ix_partner_stock_dims", "ix_partner_stock_period",
                "ix_prices_dims", "ix_rates_dims", "ix_sales_dims", "ix_stock_dims", "ix_till_period", "pk_batch_stock", "pk_batch_stock_totals",
                "pk_dealer_stock", "pk_dealer_stock_totals", "pk_discounts", "pk_document_prices", "pk_monthly_stock",
                "pk_monthly_stock_totals", "pk_partner_stock", "pk_partner_stock_totals", "pk_prices", "pk_rates", "pk_sales",
                "pk_settings", "pk_stock", "pk_till", "pk_till_totals",
            },
            indexes.Select(index => index.IndexName).ToArray());
    }

    public sealed class TableNameRow
    {
        public string TableName { get; set; } = string.Empty;
    }

    public sealed class IndexRow
    {
        public string IndexName { get; set; } = string.Empty;
    }
}
