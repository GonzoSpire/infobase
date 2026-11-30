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

        Assert.Equal(new[] { "document_prices", "prices", "sales", "settings", "stock" }, tables.Select(table => table.TableName).ToArray());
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
                "ix_document_prices_dims", "ix_prices_dims", "ix_sales_dims", "ix_stock_dims", "pk_document_prices", "pk_prices",
                "pk_sales", "pk_settings", "pk_stock",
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
