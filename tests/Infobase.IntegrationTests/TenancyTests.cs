using System.Data;
using Infobase.Catalogs;
using Infobase.Documents;
using Infobase.IntegrationTests.Support;
using Infobase.Registers;
using Infobase.Tests.Samples;
using Npgsql;
using Xunit;

namespace Infobase.IntegrationTests;

// The tables of these tests live in the database of the other tests, under names of their own,
// and go after every test: the tests of the schema expect the tables of their store alone. The
// rows are read and written under a role that owns no table and bypasses no policy: the login
// of the tests owns every table, and row-level security does not bind an owner.
[Collection(PostgresFixture.CollectionName)]
public sealed class TenancyTests(PostgresFixture fixture) : IAsyncLifetime
{
    // What the login of an application is: the policy binds it, whether it is forced or not.
    private const string AppRole = "infobase_tenant_app";

    private static readonly DateTimeOffset March15 = new(2026, 3, 15, 12, 0, 0, TimeSpan.Zero);

    private static readonly DateTimeOffset March17 = new(2026, 3, 17, 12, 0, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        if (!fixture.Available)
        {
            return;
        }

        await using (var store = CreateStore())
        {
            // Twice: the second run meets the policy of every table and keeps it.
            await store.EnsureCreatedAsync(Ct);
            await store.EnsureCreatedAsync(Ct);
        }

        await using var connection = new NpgsqlConnection(fixture.ConnectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand($$"""
            DO $infobase$
            BEGIN
                IF NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = '{{AppRole}}') THEN
                    CREATE ROLE {{AppRole}} NOLOGIN;
                END IF;
            END
            $infobase$;
            GRANT USAGE ON SCHEMA "reg", "cat", "doc" TO {{AppRole}};
            """, connection);
        await command.ExecuteNonQueryAsync(Ct);
        await GrantAsync();
    }

    // What a login of an application needs on the tables: a table made again needs it again, as a grant covers the tables that exist when it runs.
    private async Task GrantAsync()
    {
        await using var connection = new NpgsqlConnection(fixture.ConnectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(
            $"GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA \"reg\", \"cat\", \"doc\" TO {AppRole}", connection);
        await command.ExecuteNonQueryAsync(Ct);
    }

    // Their policies and indexes go with the tables.
    public async ValueTask DisposeAsync()
    {
        if (!fixture.Available)
        {
            return;
        }

        await using var connection = new NpgsqlConnection(fixture.ConnectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(
            "DROP TABLE IF EXISTS \"reg\".\"tenant_prices\", \"reg\".\"tenant_stock\", \"reg\".\"tenant_stock_totals\", \"reg\".\"tenant_discounts\", "
            + "\"cat\".\"tenant_nomenclature\", \"cat\".\"tenant_units\", \"cat\".\"tenant_partners\"",
            connection);
        await command.ExecuteNonQueryAsync(Ct);
    }

    [Fact]
    public async Task Two_tenants_hold_one_key_apart_and_read_their_rows_alone()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = CreateStore();
        var nomenclature = Guid.NewGuid();
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        await WritePriceAsync(store, first, nomenclature, 10m);
        await WritePriceAsync(store, second, nomenclature, 20m);

        Assert.Equal(10m, await PriceOfAsync(store, first, nomenclature));
        Assert.Equal(20m, await PriceOfAsync(store, second, nomenclature));

        // What owns every table sees both: the rows are two, not one written over the other.
        await using var owner = new NpgsqlConnection(fixture.ConnectionString);
        await owner.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(
            "SELECT count(DISTINCT tenant_id) FROM reg.tenant_prices WHERE nomenclature = $1", owner);
        command.Parameters.AddWithValue(nomenclature);
        Assert.Equal(2L, (long)(await command.ExecuteScalarAsync(Ct))!);
    }

    [Fact]
    public async Task A_write_by_a_filter_touches_the_tenant_of_its_transaction_alone()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = CreateStore();
        var nomenclature = Guid.NewGuid();
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        await WritePriceAsync(store, first, nomenclature, 10m);
        await WritePriceAsync(store, second, nomenclature, 20m);

        // The filter names no tenant: the policy keeps the delete to the tenant of the transaction.
        var set = PriceOf(nomenclature, 11m);
        set.Filter = x => x.PriceType == "retail";
        await InTenantAsync(store, first, session => session.WriteAsync(set, Ct));

        Assert.Equal(11m, await PriceOfAsync(store, first, nomenclature));
        Assert.Equal(20m, await PriceOfAsync(store, second, nomenclature));
    }

    [Fact]
    public async Task A_code_is_unique_within_a_tenant_alone()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = CreateStore();
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        await InTenantAsync(store, first, session => session.InsertAsync(new TenantNomenclature { Code = "00000000001", Description = "Lens" }, Ct));
        await InTenantAsync(store, second, session => session.InsertAsync(new TenantNomenclature { Code = "00000000001", Description = "Lens" }, Ct));

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            InTenantAsync(store, first, session => session.InsertAsync(new TenantNomenclature { Code = "00000000001", Description = "Again" }, Ct)));

        Assert.Contains("is not unique in the catalog 'tenant_nomenclature'", error.Message);
    }

    [Fact]
    public async Task A_group_of_another_tenant_is_no_parent()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = CreateStore();
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        var group = new TenantNomenclature { Code = "00000000001", Description = "Lenses", IsGroup = true };
        await InTenantAsync(store, first, session => session.InsertAsync(group, Ct));

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            InTenantAsync(
                store,
                second,
                session => session.InsertAsync(new TenantNomenclature { Code = "00000000001", Description = "Lens 50mm", Parent = group.Id }, Ct)));

        Assert.Contains($"The parent '{group.Id}' of the element", error.Message);
        Assert.Contains("is not an element of the catalog 'tenant_nomenclature'", error.Message);
    }

    [Fact]
    public async Task The_totals_are_kept_per_tenant()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = CreateStore();
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        await ReceiveAsync(store, first, 5m);
        await ReceiveAsync(store, second, 7m);

        Assert.Equal(5m, await StockOfAsync(store, first));
        Assert.Equal(7m, await StockOfAsync(store, second));
    }

    [Fact]
    public async Task Without_the_setting_of_the_tenant_nothing_is_read_and_nothing_is_written()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = CreateStore();
        var nomenclature = Guid.NewGuid();
        await WritePriceAsync(store, Guid.NewGuid(), nomenclature, 10m);

        var read = await InTenantAsync(store, null, session => session.SliceLastAsync<TenantPrice>(March15, condition: null, cancellationToken: Ct));
        Assert.Empty(read);

        // The column of the tenant takes no NULL: the insert is refused by the database.
        await Assert.ThrowsAsync<PostgresException>(
            () => InTenantAsync(store, null, session => session.InsertAsync(new TenantNomenclature { Code = "00000000001" }, Ct)));
    }

    [Fact]
    public async Task Every_table_of_the_store_has_its_policy_of_the_tenant()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var connection = new NpgsqlConnection(fixture.ConnectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand("""
            SELECT n.nspname, c.relname, c.relrowsecurity, c.relforcerowsecurity,
                   EXISTS (SELECT 1 FROM pg_policies p
                           WHERE p.schemaname = n.nspname AND p.tablename = c.relname AND p.policyname = 'tenant')
            FROM pg_class c
            JOIN pg_namespace n ON n.oid = c.relnamespace
            WHERE c.relkind = 'r' AND n.nspname IN ('reg', 'cat', 'doc') AND c.relname LIKE 'tenant\_%'
            ORDER BY n.nspname, c.relname
            """, connection);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        var tables = new List<(string Schema, string Table, bool Secured)>();
        while (await reader.ReadAsync(Ct))
        {
            tables.Add((reader.GetString(0), reader.GetString(1), reader.GetBoolean(2) && reader.GetBoolean(3) && reader.GetBoolean(4)));
        }

        Assert.Equal(
            new[]
            {
                ("cat", "tenant_nomenclature"), ("cat", "tenant_partners"), ("cat", "tenant_units"), ("doc", "tenant_receipts"),
                ("reg", "tenant_discounts"), ("reg", "tenant_prices"), ("reg", "tenant_receipt_stock"), ("reg", "tenant_receipt_stock_totals"),
                ("reg", "tenant_stock"), ("reg", "tenant_stock_totals"),
            },
            tables.Select(table => (table.Schema, table.Table)).ToArray());
        Assert.All(tables, table => Assert.True(table.Secured, $"{table.Schema}.{table.Table}"));
    }

    [Fact]
    public async Task A_document_belongs_to_the_tenant_of_its_transaction_and_every_tenant_numbers_its_documents_apart()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = CreateStore();
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        var prefix = Guid.NewGuid().ToString("N")[..2].ToUpperInvariant();

        var receipt = await InTenantAsync(store, first, async session =>
        {
            var document = new TenantReceipt { Date = March15, NumberPrefix = prefix };
            await session.PostAsync(new Posting(document) { Movements(5m) }, Ct);
            return document;
        });

        Assert.Equal(prefix + "000000001", receipt.Number);
        Assert.True(receipt.Posted);

        // The same number goes into another tenant, which sees neither the document of the first nor its movements.
        var other = await InTenantAsync(
            store,
            second,
            async session =>
            {
                var document = new TenantReceipt { Date = March15, NumberPrefix = prefix };
                await session.PostAsync(new Posting(document) { Movements(7m) }, Ct);
                Assert.Null(await session.GetAsync<TenantReceipt>(receipt.Id, Ct));
                Assert.Empty(await session.RecordsAsync<TenantReceiptStockMovement>(x => x.Recorder == receipt.Id, Ct));
                return document;
            });

        Assert.Equal(prefix + "000000001", other.Number);
        Assert.Equal(5m, await ReceivedAsync(store, first));
        Assert.Equal(7m, await ReceivedAsync(store, second));

        // A number which another tenant stored is free here: a number is unique within a tenant.
        await InTenantAsync(
            store,
            second,
            session => session.InsertAsync(new TenantReceipt { Date = March15, Number = prefix + "000000007" }, Ct));
        var given = await InTenantAsync(
            store,
            first,
            async session =>
            {
                var document = new TenantReceipt { Date = March15, Number = prefix + "000000007" };
                await session.InsertAsync(document, Ct);
                return document.Number;
            });

        Assert.Equal(prefix + "000000007", given);
    }

    [Fact]
    public async Task A_tenant_finds_no_element_of_another_tenant_behind_a_reference()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = CreateStore(checkReferences: true);
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        var partner = await InTenantAsync(store, first, async session =>
        {
            var element = new TenantPartner { Code = "000000001", Description = "Acme" };
            await session.InsertAsync(element, Ct);
            return element;
        });

        // The second tenant does not see the element of the first: behind a reference it is not stored.
        var error = await InTenantAsync(
            store, second, session => Assert.ThrowsAsync<InvalidOperationException>(() => session.WriteAsync(Discount(partner), Ct)));

        Assert.Equal(
            $"Nothing was written to the register 'tenant_discounts': the dimension 'Partner' of its records names the element '{partner.Id}' "
            + "of the catalog 'tenant_partners', which is not stored.",
            error.Message);

        // In its own tenant the element is stored: the write goes, and what refers to it is read there alone.
        await InTenantAsync(store, first, session => session.WriteAsync(Discount(partner), Ct));
        Assert.Equal(
            [("tenant_discounts", 1L)],
            (await InTenantAsync(store, first, session => session.UsedByAsync<TenantPartner>(partner.Id, Ct)))
            .Select(use => (use.Name, use.Count)).ToArray());
        Assert.Empty(await InTenantAsync(store, second, session => session.UsedByAsync<TenantPartner>(partner.Id, Ct)));
    }

    [Fact]
    public async Task A_session_over_the_connection_of_the_caller_leaves_the_connection_and_the_transaction_to_it()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = CreateStore();
        await using var connection = new NpgsqlConnection(fixture.ConnectionString);
        await connection.OpenAsync(Ct);
        await using var transaction = await connection.BeginTransactionAsync(Ct);
        var session = await store.OpenSessionAsync(connection, transaction);

        Assert.Contains("The transaction is the caller's", (await Assert.ThrowsAsync<InvalidOperationException>(() => session.CommitAsync(Ct))).Message);
        Assert.Contains("The transaction is the caller's", (await Assert.ThrowsAsync<InvalidOperationException>(() => session.RollbackAsync(Ct))).Message);

        await session.DisposeAsync();

        Assert.Equal(ConnectionState.Open, connection.State);
        await using (var command = new NpgsqlCommand("SELECT 1", connection, transaction))
        {
            Assert.Equal(1, (int)(await command.ExecuteScalarAsync(Ct))!);
        }

        await transaction.CommitAsync(Ct);
    }

    [Fact]
    public async Task A_set_is_written_in_the_tenant_of_its_transaction_alone()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = CreateStore();
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        var group = new TenantNomenclature { Id = Guid.NewGuid(), Code = "00000000001", Description = "Lenses", IsGroup = true };
        await InTenantAsync(store, first, session => session.InsertAsync(group, Ct));

        // The same codes go into another tenant, under no group of the first one.
        var lenses = new[]
        {
            new TenantNomenclature { Code = "00000000002", Description = "Lens 50mm", Parent = group.Id },
            new TenantNomenclature { Code = "00000000003", Description = "Lens 85mm", Parent = group.Id },
        };
        await InTenantAsync(store, first, session => session.InsertManyAsync(lenses, Ct));
        await InTenantAsync(
            store,
            second,
            session => session.InsertManyAsync(
                new[]
                {
                    new TenantNomenclature { Code = "00000000002", Description = "Lens 50mm" },
                    new TenantNomenclature { Code = "00000000003", Description = "Lens 85mm" },
                },
                Ct));

        // The group of the first tenant is no parent in the second, and a code is unique inside a tenant alone.
        var orphan = await Assert.ThrowsAsync<CatalogWriteException>(() =>
            InTenantAsync(store, second, session => session.InsertManyAsync(
                new[] { new TenantNomenclature { Code = "00000000004", Parent = group.Id } }, Ct)));
        var duplicate = await Assert.ThrowsAsync<CatalogWriteException>(() =>
            InTenantAsync(store, first, session => session.InsertManyAsync(
                new[]
                {
                    new TenantNomenclature { Code = "00000000002", Description = "Again" },
                    new TenantNomenclature { Code = "00000000005", Description = "Never written" },
                },
                Ct)));

        Assert.Contains("is not an element of the catalog 'tenant_nomenclature'", Assert.Single(orphan.Refused).Reason);
        Assert.Contains("is not unique in the catalog 'tenant_nomenclature'", duplicate.Refused[0].Reason);
        Assert.Equal(3, await InTenantAsync(store, first, async session =>
            (await session.SelectAsync<TenantNomenclature>(cancellationToken: Ct)).Count));
        Assert.Equal(2, await InTenantAsync(store, second, async session =>
            (await session.SelectAsync<TenantNomenclature>(cancellationToken: Ct)).Count));
    }

    [Fact]
    public async Task A_tenant_moves_an_element_under_a_parent_of_its_own_alone()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = CreateStore();
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        var lenses = new TenantNomenclature { Id = Guid.NewGuid(), Code = "00000000001", Description = "Lenses", IsGroup = true };
        var filters = new TenantNomenclature { Id = Guid.NewGuid(), Code = "00000000002", Description = "Filters", IsGroup = true };
        await InTenantAsync(store, first, session => session.InsertManyAsync([lenses, filters], Ct));
        var lens = new TenantNomenclature { Id = Guid.NewGuid(), Code = "00000000003", Description = "Lens 50mm", Parent = lenses.Id };
        await InTenantAsync(store, first, session => session.InsertAsync(lens, Ct));

        // A group of another tenant, which the policy of the column keeps out of the first one.
        var foreign = new TenantNomenclature { Id = Guid.NewGuid(), Code = "00000000004", Description = "Foreign", IsGroup = true };
        await InTenantAsync(store, second, session => session.InsertAsync(foreign, Ct));

        await InTenantAsync(store, first, session => session.MoveAsync<TenantNomenclature>(lens.Id, filters.Id, cancellationToken: Ct));

        Assert.Equal(filters.Id, await InTenantAsync(store, first, async session => (await session.GetAsync<TenantNomenclature>(lens.Id, Ct))!.Parent));

        // A group of another tenant is no parent to move under, and the element stays where it was.
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            InTenantAsync(store, first, session => session.MoveAsync<TenantNomenclature>(lens.Id, foreign.Id, cancellationToken: Ct)));

        Assert.Contains($"The parent '{foreign.Id}' of the element '{lens.Id}'", error.Message);
        Assert.Contains("is not an element of the catalog 'tenant_nomenclature'", error.Message);
        Assert.Equal(filters.Id, await InTenantAsync(store, first, async session => (await session.GetAsync<TenantNomenclature>(lens.Id, Ct))!.Parent));
    }

    [Fact]
    public async Task A_tenant_queries_and_counts_its_elements_alone()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = CreateStore();
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        await InTenantAsync(store, first, session => session.InsertManyAsync(
        [
            new TenantNomenclature { Code = "00000000001", Description = "Lens" },
            new TenantNomenclature { Code = "00000000002", Description = "Filter" },
        ], Ct));
        await InTenantAsync(store, second, session => session.InsertAsync(new TenantNomenclature { Code = "00000000001", Description = "Foreign" }, Ct));

        // The policy of the column narrows the query and the count to the rows of the tenant of the transaction.
        Assert.Equal("Filter", await InTenantAsync(store, first, async session =>
            (await session.Query<TenantNomenclature>().OrderByDescending(x => x.Code).ToListAsync(Ct))[0].Description));
        Assert.Equal(2L, await InTenantAsync(store, first, session => session.Query<TenantNomenclature>().CountAsync(Ct)));
        Assert.Equal(1L, await InTenantAsync(store, second, session => session.Query<TenantNomenclature>().CountAsync(Ct)));
    }

    [Fact]
    public async Task Tenants_number_their_codes_apart()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = CreateStore();
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();

        // The greatest code is read among the rows of the tenant alone, and the lock is that of its series alone.
        Assert.Equal("00000000001", await NumberAsync(store, first));
        Assert.Equal("00000000001", await NumberAsync(store, second));
        Assert.Equal("00000000002", await NumberAsync(store, first));
    }

    [Fact]
    public async Task A_tenant_does_not_wait_for_the_numbering_of_another()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = CreateStore();
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();

        // The first tenant holds the lock of its series with a transaction left open.
        await using var application = await ApplicationTransactionAsync(first);
        await using var holding = await store.OpenSessionAsync(application.Connection, application.Transaction);
        var held = new TenantNomenclature { Description = "Held" };
        await holding.InsertAsync(held, Ct);

        Assert.Equal("00000000001", await NumberAsync(store, second).WaitAsync(TimeSpan.FromSeconds(10), Ct));
        await application.Transaction.CommitAsync(Ct);
        Assert.Equal("00000000001", held.Code);
    }

    [Fact]
    public async Task EnsureCreatedAsync_writes_no_predefined_element_and_every_tenant_writes_its_own()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = CreateStore();
        await using (var connection = new NpgsqlConnection(fixture.ConnectionString))
        {
            await connection.OpenAsync(Ct);
            await using var drop = new NpgsqlCommand("DROP TABLE IF EXISTS \"cat\".\"tenant_units\"", connection);
            await drop.ExecuteNonQueryAsync(Ct);
        }

        var first = Guid.NewGuid();
        var second = Guid.NewGuid();

        // A predefined element is a row of a tenant: the script makes the table and writes none of them.
        await store.EnsureCreatedAsync(Ct);
        await GrantAsync();
        Assert.Equal(0L, await UnitsAsync());

        var pieceOfFirst = await WriteUnitsAsync(store, first);
        var pieceOfSecond = await WriteUnitsAsync(store, second);

        // Every tenant has its own elements, with ids of its own, and what owns every table sees both.
        Assert.NotEqual(pieceOfFirst, pieceOfSecond);
        Assert.Equal(pieceOfFirst, await PieceAsync(store, first));
        Assert.Equal(pieceOfSecond, await PieceAsync(store, second));
        Assert.Equal(2L, await UnitsAsync("Piece"));

        // A second write in a tenant finds nothing absent.
        Assert.Equal(pieceOfFirst, await WriteUnitsAsync(store, first));
        Assert.Equal(2L, await UnitsAsync("Piece"));
    }

    [Fact]
    public async Task A_tenant_does_not_wait_for_the_predefined_write_of_another()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = CreateStore();
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();

        // The first tenant holds the lock of the predefined elements with a transaction left open.
        await using var application = await ApplicationTransactionAsync(first);
        await using var holding = await store.OpenSessionAsync(application.Connection, application.Transaction);
        await holding.WritePredefinedAsync(Ct);

        var pieceOfSecond = await WriteUnitsAsync(store, second).WaitAsync(TimeSpan.FromSeconds(10), Ct);
        await application.Transaction.CommitAsync(Ct);

        Assert.NotEqual(await PieceAsync(store, first), pieceOfSecond);
    }

    // The code the library gave to an element written without one, in the transaction of its tenant.
    private Task<string?> NumberAsync(InfobaseStore store, Guid tenant) =>
        InTenantAsync(store, tenant, async session =>
        {
            var element = new TenantNomenclature { Description = "Numbered" };
            await session.InsertAsync(element, Ct);
            return element.Code;
        });

    // The predefined elements of the units written in the transaction of the tenant, and the id of the piece read by name after.
    private Task<Guid> WriteUnitsAsync(InfobaseStore store, Guid tenant) =>
        InTenantAsync(store, tenant, async session =>
        {
            await session.WritePredefinedAsync(Ct);
            return (await session.GetPredefinedAsync<TenantUnit>(nameof(TenantUnit.Piece), Ct))!.Id;
        });

    private Task<Guid> PieceAsync(InfobaseStore store, Guid tenant) =>
        InTenantAsync(store, tenant, async session => (await session.GetPredefinedAsync<TenantUnit>(nameof(TenantUnit.Piece), Ct))!.Id);

    // How many rows of the units the store keeps, of one predefined name when one is given: what owns every table sees every tenant.
    private async Task<long> UnitsAsync(string? name = null)
    {
        await using var connection = new NpgsqlConnection(fixture.ConnectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(
            name is null
                ? "SELECT count(*) FROM cat.tenant_units"
                : "SELECT count(*) FROM cat.tenant_units WHERE predefined = $1",
            connection);
        if (name is not null)
        {
            command.Parameters.AddWithValue(name);
        }

        return (long)(await command.ExecuteScalarAsync(Ct))!;
    }

    /// <summary>A store that keeps tenants, with the samples of the tenants, which checks references when asked to.</summary>
    private InfobaseStore CreateStore(bool checkReferences = false) => new(options =>
    {
        options.WithConnectionString(fixture.ConnectionString)
            .WithTenancy()
            .Register<TenantPrice>()
            .Register<TenantStockMovement>()
            .Register<TenantDiscount>()
            .Register<TenantReceiptStockMovement>()
            .Catalog<TenantNomenclature>()
            .Catalog<TenantUnit>()
            .Catalog<TenantPartner>()
            .Document<TenantReceipt>();

        if (checkReferences)
        {
            options.WithReferenceChecks();
        }
    });

    private static RegisterSet<TenantDiscount> Discount(TenantPartner partner) => new()
    {
        Records = { new TenantDiscount { Period = March15, Partner = partner, Percent = 10m } },
    };

    /// <summary>
    /// Runs an action in a transaction under the role of an application and, for the transaction
    /// alone, with the setting of the tenant; without a tenant, with no setting at all.
    /// </summary>
    private async Task<T> InTenantAsync<T>(InfobaseStore store, Guid? tenant, Func<InfobaseSession, Task<T>> action)
    {
        await using var application = await ApplicationTransactionAsync(tenant);
        await using var session = await store.OpenSessionAsync(application.Connection, application.Transaction);
        var result = await action(session);
        await application.Transaction.CommitAsync(Ct);
        return result;
    }

    /// <summary>
    /// A transaction under the role of an application and, for the transaction alone, with the
    /// setting of the tenant; without a tenant, with no setting at all. The caller commits it.
    /// </summary>
    private async Task<ApplicationTransaction> ApplicationTransactionAsync(Guid? tenant)
    {
        var connection = new NpgsqlConnection(fixture.ConnectionString);
        await connection.OpenAsync(Ct);
        var transaction = await connection.BeginTransactionAsync(Ct);
        await using (var role = new NpgsqlCommand($"SET LOCAL ROLE {AppRole}", connection, transaction))
        {
            await role.ExecuteNonQueryAsync(Ct);
        }

        if (tenant is { } id)
        {
            await using var setting = new NpgsqlCommand("SELECT set_config('infobase.tenant_id', $1, true)", connection, transaction);
            setting.Parameters.AddWithValue(id.ToString());
            await setting.ExecuteNonQueryAsync(Ct);
        }

        return new ApplicationTransaction(connection, transaction);
    }

    // What is left open goes with it: disposing of the transaction closes its connection, and what was not committed rolls back.
    private sealed class ApplicationTransaction(NpgsqlConnection connection, NpgsqlTransaction transaction) : IAsyncDisposable
    {
        public NpgsqlConnection Connection { get; } = connection;

        public NpgsqlTransaction Transaction { get; } = transaction;

        public async ValueTask DisposeAsync() => await Connection.DisposeAsync();
    }

    private Task InTenantAsync(InfobaseStore store, Guid? tenant, Func<InfobaseSession, Task> action) =>
        InTenantAsync<object?>(store, tenant, async session =>
        {
            await action(session);
            return null;
        });

    private static RegisterSet<TenantPrice> PriceOf(Guid nomenclature, decimal value) => new()
    {
        Records = { new TenantPrice { Period = March15, Nomenclature = nomenclature, PriceType = "retail", Value = value } },
    };

    private Task WritePriceAsync(InfobaseStore store, Guid tenant, Guid nomenclature, decimal value) =>
        InTenantAsync(store, tenant, session => session.WriteAsync(PriceOf(nomenclature, value), Ct));

    private Task<decimal> PriceOfAsync(InfobaseStore store, Guid tenant, Guid nomenclature) =>
        InTenantAsync(
            store,
            tenant,
            async session => Assert.Single(await session.RecordsAsync<TenantPrice>(x => x.Nomenclature == nomenclature, Ct)).Value);

    private static RegisterSet<TenantStockMovement> Receipt(decimal quantity) => new()
    {
        Recorder = Guid.NewGuid(),
        Period = March15,
        Records = { new TenantStockMovement { Movement = MovementType.Income, Store = "main", Quantity = quantity } },
    };

    private Task ReceiveAsync(InfobaseStore store, Guid tenant, decimal quantity) =>
        InTenantAsync(store, tenant, session => session.WriteAsync(Receipt(quantity), Ct));

    private Task<decimal> StockOfAsync(InfobaseStore store, Guid tenant) =>
        InTenantAsync(
            store,
            tenant,
            async session => Assert.Single(await session.BalanceAsync<TenantStockMovement>(March17, cancellationToken: Ct)).Quantity);

    // Goods received into the store of a receipt: the movements of a posting, whose recorder the posting gives.
    private static RegisterSet<TenantReceiptStockMovement> Movements(decimal quantity) => new()
    {
        Records = { new TenantReceiptStockMovement { Movement = MovementType.Income, Store = "main", Quantity = quantity } },
    };

    private Task<decimal> ReceivedAsync(InfobaseStore store, Guid tenant) =>
        InTenantAsync(
            store,
            tenant,
            async session => Assert.Single(await session.BalanceAsync<TenantReceiptStockMovement>(March17, cancellationToken: Ct)).Quantity);
}
