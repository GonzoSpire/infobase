using Infobase.Catalogs;
using Infobase.IntegrationTests.Support;
using Infobase.Tests.Samples;
using Npgsql;
using NpgsqlTypes;
using Xunit;

namespace Infobase.IntegrationTests;

// The predefined elements of the catalogs that declare them, on tables shared with the other tests. A test that needs a table
// as it was before any of them was written drops it and lets EnsureCreatedAsync write it again.
[Collection(PostgresFixture.CollectionName)]
public sealed class CatalogPredefinedTests(PostgresFixture fixture)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task EnsureCreatedAsync_writes_the_predefined_elements_that_are_absent_and_nothing_twice()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = await CreateStoreAsync();
        await using var session = await store.OpenSessionAsync(Ct);

        var dollar = (await session.GetPredefinedAsync<Currency>(nameof(Currency.Usd), Ct))!;

        Assert.Equal("USD", dollar.Code);
        Assert.Equal("US dollar", dollar.Description);
        Assert.Equal("Usd", dollar.Predefined);
        Assert.False(dollar.DeletionMark);
        Assert.NotEqual(0L, dollar.Version);

        // A predefined element is read like any other: by its id, and among the rows of a condition over its name.
        Assert.Equal("Usd", (await session.GetAsync<Currency>(dollar.Id, Ct))!.Predefined);
        Assert.Equal(
            ["Eur", "Usd"],
            (await session.SelectAsync<Currency>(x => x.Predefined != null, cancellationToken: Ct)).Select(element => element.Predefined));

        // What is stored is left as it is: a second write finds nothing absent.
        await store.EnsureCreatedAsync(Ct);
        await session.WritePredefinedAsync(Ct);

        Assert.Equal(dollar.Id, (await session.GetPredefinedAsync<Currency>(nameof(Currency.Usd), Ct))!.Id);
        Assert.Equal(2, (await session.SelectAsync<Currency>(x => x.Predefined != null, cancellationToken: Ct)).Count);
    }

    [Fact]
    public async Task The_first_write_numbers_an_element_declared_without_a_code_in_the_series_of_its_owner()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await DropAsync("\"cat\".\"wheels\"", "\"cat\".\"vehicles\"");
        await using var store = await CreateStoreAsync();
        await using var session = await store.OpenSessionAsync(Ct);

        var truck = (await session.GetPredefinedAsync<Vehicle>(nameof(Vehicle.Truck), Ct))!;
        var front = (await session.GetPredefinedAsync<Wheel>(nameof(Wheel.Front), Ct))!;

        // The requisites of a declaration are written with it, an owner given by a name is the predefined element of that name, and the code is the next of its series.
        Assert.Equal(3, truck.Axes);
        Assert.Equal("TRUCK", truck.Code);
        Assert.Equal(truck.Id, front.Owner);
        Assert.Equal("0001", front.Code);
        Assert.Equal("Front", front.Description);
        Assert.Equal("Front", front.Predefined);
    }

    [Fact]
    public async Task A_predefined_group_is_written_before_the_element_declared_under_it()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = await CreateStoreAsync();
        await using var session = await store.OpenSessionAsync(Ct);

        var office = (await session.GetPredefinedAsync<Category>(nameof(Category.Office), Ct))!;
        var paper = (await session.GetPredefinedAsync<Category>(nameof(Category.Paper), Ct))!;

        Assert.True(office.IsGroup);
        Assert.Null(office.Code);
        Assert.Equal(office.Id, paper.Parent);
        Assert.Equal("0001", paper.Code);
        Assert.Equal([paper.Id], (await session.SelectByParentAsync<Category>(office.Id, cancellationToken: Ct)).Select(element => element.Id));
    }

    [Fact]
    public async Task An_element_is_never_inserted_predefined_alone_or_in_a_set_however_its_object_is_marked()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = await CreateStoreAsync();
        await using var session = await store.OpenSessionAsync(Ct);
        var truck = (await session.GetPredefinedAsync<Vehicle>(nameof(Vehicle.Truck), Ct))!;

        var spare = new Wheel { Owner = truck.Id, Description = "Spare", Predefined = "Spare" };
        await session.InsertAsync(spare, Ct);
        var set = new[]
        {
            new Wheel { Owner = truck.Id, Description = "Rear", Predefined = "Rear" },
            new Wheel { Owner = truck.Id, Description = "Left", Predefined = "Left" },
        };
        await session.InsertManyAsync(set, Ct);

        // A predefined element comes from its declaration alone.
        Assert.Null(spare.Predefined);
        Assert.Null((await session.GetAsync<Wheel>(spare.Id, Ct))!.Predefined);
        foreach (var element in set)
        {
            Assert.Null(element.Predefined);
            Assert.Null((await session.GetAsync<Wheel>(element.Id, Ct))!.Predefined);
        }

        Assert.Equal(["Front"], (await session.SelectAsync<Wheel>(x => x.Predefined != null, cancellationToken: Ct)).Select(element => element.Predefined));
    }

    [Fact]
    public async Task A_predefined_element_is_updated_and_moved_like_any_other_and_stays_predefined()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = await CreateStoreAsync();
        await using var session = await store.OpenSessionAsync(Ct);
        var office = (await session.GetPredefinedAsync<Category>(nameof(Category.Office), Ct))!;
        var paper = (await session.GetPredefinedAsync<Category>(nameof(Category.Paper), Ct))!;
        var archive = new Category { Description = "Archive " + Guid.NewGuid(), IsGroup = true };
        await session.InsertAsync(archive, Ct);

        try
        {
            // The object carries the name it was read with, and the update writes everything but the name.
            paper.Description = "Paper A4";
            paper.Predefined = "Rewritten";
            await session.UpdateAsync(paper, Ct);
            await session.MoveAsync<Category>(paper.Id, archive.Id, paper.Version, cancellationToken: Ct);

            var moved = (await session.GetAsync<Category>(paper.Id, Ct))!;
            Assert.Equal("Paper A4", moved.Description);
            Assert.Equal(archive.Id, moved.Parent);
            Assert.Equal("Paper", moved.Predefined);
        }
        finally
        {
            // Back under its predefined group as it was declared, and the group goes.
            await session.MoveAsync<Category>(paper.Id, office.Id, cancellationToken: Ct);
            await session.DeleteAsync<Category>(archive.Id, cancellationToken: Ct);
            var restored = (await session.GetAsync<Category>(paper.Id, Ct))!;
            restored.Description = "Paper";
            await session.UpdateAsync(restored, Ct);
        }
    }

    [Fact]
    public async Task A_predefined_element_is_never_deleted_alone_or_in_a_set()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = await CreateStoreAsync();
        await using var session = await store.OpenSessionAsync(Ct);
        var dollar = (await session.GetPredefinedAsync<Currency>(nameof(Currency.Usd), Ct))!;
        var euro = (await session.GetPredefinedAsync<Currency>(nameof(Currency.Eur), Ct))!;

        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => session.DeleteAsync<Currency>(dollar.Id, cancellationToken: Ct));

        Assert.Equal($"The element '{dollar.Id}' of the catalog 'currencies' is the predefined element 'Usd' and cannot be deleted.", error.Message);

        var set = await Assert.ThrowsAsync<CatalogWriteException>(
            () => session.DeleteManyAsync<Currency>([(dollar.Id, 0L), (euro.Id, euro.Version)], Ct));

        Assert.Equal(
            [$"The element '{dollar.Id}' of the catalog 'currencies' is the predefined element 'Usd' and cannot be deleted.",
             $"The element '{euro.Id}' of the catalog 'currencies' is the predefined element 'Eur' and cannot be deleted."],
            set.Refused.Select(refused => refused.Reason).ToArray());
        Assert.NotNull(await session.GetAsync<Currency>(dollar.Id, Ct));
        Assert.NotNull(await session.GetAsync<Currency>(euro.Id, Ct));
    }

    [Fact]
    public async Task An_owner_of_a_predefined_element_is_not_deleted()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = await CreateStoreAsync();
        await using var session = await store.OpenSessionAsync(Ct);
        var front = (await session.GetPredefinedAsync<Wheel>(nameof(Wheel.Front), Ct))!;
        var van = new Vehicle { Code = Code(), Description = "Van" };
        await session.InsertAsync(van, Ct);

        // The library writes a predefined element under a predefined owner alone. The SQL of the application can put one under another.
        await OwnAsync(session, front.Id, van.Id);
        try
        {
            var error = await Assert.ThrowsAsync<InvalidOperationException>(
                () => session.DeleteAsync<Vehicle>(van.Id, cancellationToken: Ct));

            Assert.Equal(
                $"The element '{van.Id}' of the catalog 'vehicles' owns a predefined element, in the catalogs it owns, and cannot be deleted.",
                error.Message);
            var set = await Assert.ThrowsAsync<CatalogWriteException>(() => session.DeleteManyAsync<Vehicle>([(van.Id, 0L)], Ct));
            Assert.Contains("owns a predefined element, in the catalogs it owns, and cannot be deleted.", Assert.Single(set.Refused).Reason);
            Assert.NotNull(await session.GetAsync<Vehicle>(van.Id, Ct));
        }
        finally
        {
            await OwnAsync(session, front.Id, front.Owner!.Value);
            await session.DeleteAsync<Vehicle>(van.Id, cancellationToken: Ct);
        }
    }

    [Fact]
    public async Task A_predefined_element_is_never_marked_for_deletion()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = await CreateStoreAsync();
        await using var session = await store.OpenSessionAsync(Ct);
        var dollar = (await session.GetPredefinedAsync<Currency>(nameof(Currency.Usd), Ct))!;

        // Setting the mark and clearing it are one operation: both are refused.
        foreach (var mark in new[] { true, false })
        {
            var error = await Assert.ThrowsAsync<InvalidOperationException>(
                () => session.SetDeletionMarkAsync<Currency>(dollar.Id, mark, cancellationToken: Ct));

            Assert.Equal(
                $"The element '{dollar.Id}' of the catalog 'currencies' is the predefined element 'Usd' and cannot be marked for deletion.",
                error.Message);
        }

        Assert.False((await session.GetAsync<Currency>(dollar.Id, Ct))!.DeletionMark);
    }

    [Fact]
    public async Task An_element_whose_mark_would_reach_a_predefined_element_is_not_marked()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = await CreateStoreAsync();
        await using var session = await store.OpenSessionAsync(Ct);
        var office = (await session.GetPredefinedAsync<Category>(nameof(Category.Office), Ct))!;
        var paper = (await session.GetPredefinedAsync<Category>(nameof(Category.Paper), Ct))!;
        var front = (await session.GetPredefinedAsync<Wheel>(nameof(Wheel.Front), Ct))!;
        var archive = new Category { Description = "Archive " + Guid.NewGuid(), IsGroup = true };
        var van = new Vehicle { Code = Code(), Description = "Van" };
        await session.InsertAsync(archive, Ct);
        await session.InsertAsync(van, Ct);

        string Reached(Guid id, string catalog) =>
            $"The element '{id}' of the catalog '{catalog}' has a predefined element under it, or in the catalogs it owns, and cannot be marked for deletion.";

        // Neither is predefined, and a mark would reach a predefined element through each: the group gets one moved under it,
        // and the vehicle gets the SQL of the application to own one. The library itself puts a predefined element under a predefined owner alone.
        try
        {
            await OwnAsync(session, front.Id, van.Id);
            await session.MoveAsync<Category>(paper.Id, archive.Id, cancellationToken: Ct);

            // Both ways, setting the mark and clearing it.
            foreach (var mark in new[] { true, false })
            {
                var under = await Assert.ThrowsAsync<InvalidOperationException>(
                    () => session.SetDeletionMarkAsync<Category>(archive.Id, mark, cancellationToken: Ct));
                var owns = await Assert.ThrowsAsync<InvalidOperationException>(
                    () => session.SetDeletionMarkAsync<Vehicle>(van.Id, mark, cancellationToken: Ct));

                Assert.Equal(Reached(archive.Id, "categories"), under.Message);
                Assert.Equal(Reached(van.Id, "vehicles"), owns.Message);
            }

            Assert.False((await session.GetAsync<Category>(paper.Id, Ct))!.DeletionMark);
            Assert.False((await session.GetAsync<Category>(archive.Id, Ct))!.DeletionMark);
            Assert.False((await session.GetAsync<Wheel>(front.Id, Ct))!.DeletionMark);
            Assert.False((await session.GetAsync<Vehicle>(van.Id, Ct))!.DeletionMark);
        }
        finally
        {
            await session.MoveAsync<Category>(paper.Id, office.Id, cancellationToken: Ct);
            await OwnAsync(session, front.Id, front.Owner!.Value);
            await session.DeleteAsync<Category>(archive.Id, cancellationToken: Ct);
            await session.DeleteAsync<Vehicle>(van.Id, cancellationToken: Ct);
        }
    }

    [Fact]
    public async Task An_element_with_no_predefined_element_in_its_way_is_marked_like_any_other()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = await CreateStoreAsync();
        await using var session = await store.OpenSessionAsync(Ct);
        var office = (await session.GetPredefinedAsync<Category>(nameof(Category.Office), Ct))!;
        var folder = new Category { Description = "Archive " + Guid.NewGuid(), IsGroup = true };
        await session.InsertAsync(folder, Ct);
        var sheet = new Category { Code = Code(), Description = "Sheet", Parent = folder.Id };
        await session.InsertAsync(sheet, Ct);
        try
        {
            await session.SetDeletionMarkAsync<Category>(folder.Id, cancellationToken: Ct);

            Assert.True((await session.GetAsync<Category>(folder.Id, Ct))!.DeletionMark);
            Assert.True((await session.GetAsync<Category>(sheet.Id, Ct))!.DeletionMark);
            Assert.False((await session.GetAsync<Category>(office.Id, Ct))!.DeletionMark);
        }
        finally
        {
            await session.DeleteAsync<Category>(sheet.Id, cancellationToken: Ct);
            await session.DeleteAsync<Category>(folder.Id, cancellationToken: Ct);
        }
    }

    [Fact]
    public async Task A_name_that_no_declaration_answers_is_refused_before_the_database_is_touched()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = await CreateStoreAsync();
        await using var session = await store.OpenSessionAsync(Ct);

        var undeclared = await Assert.ThrowsAsync<InvalidOperationException>(() => session.GetPredefinedAsync<Currency>("Uds", Ct));
        var none = await Assert.ThrowsAsync<InvalidOperationException>(() => session.GetPredefinedAsync<Country>("Any", Ct));

        Assert.Equal("The catalog 'currencies' has no predefined element named 'Uds': its predefined elements are 'Usd' and 'Eur'.", undeclared.Message);
        Assert.Equal(
            $"The catalog 'countries' has no predefined elements: declare them in '{typeof(Country).FullName}' with [Predefined].",
            none.Message);
    }

    [Fact]
    public async Task A_row_that_keeps_a_name_no_declaration_answers_is_still_predefined_to_a_delete_and_to_a_mark()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = await CreateStoreAsync();
        await using var session = await store.OpenSessionAsync(Ct);

        // The row of a declaration removed from the class keeps its name. The library writes a declared name alone: the SQL of the application stands for what the removal left behind.
        var gone = new Currency { Code = Guid.NewGuid().ToString("N")[..3].ToUpperInvariant(), Description = "Gone" };
        await session.InsertAsync(gone, Ct);
        await NameAsync(session, gone.Id, "Gone");
        try
        {
            var deleted = await Assert.ThrowsAsync<InvalidOperationException>(
                () => session.DeleteAsync<Currency>(gone.Id, cancellationToken: Ct));
            var marked = await Assert.ThrowsAsync<InvalidOperationException>(
                () => session.SetDeletionMarkAsync<Currency>(gone.Id, cancellationToken: Ct));
            var byName = await Assert.ThrowsAsync<InvalidOperationException>(() => session.GetPredefinedAsync<Currency>("Gone", Ct));

            // The guards stand on the name the row stores, and the reader by name on the declarations.
            Assert.Equal($"The element '{gone.Id}' of the catalog 'currencies' is the predefined element 'Gone' and cannot be deleted.", deleted.Message);
            Assert.Equal($"The element '{gone.Id}' of the catalog 'currencies' is the predefined element 'Gone' and cannot be marked for deletion.", marked.Message);
            Assert.Equal("The catalog 'currencies' has no predefined element named 'Gone': its predefined elements are 'Usd' and 'Eur'.", byName.Message);
            Assert.Contains(
                gone.Id,
                (await session.SelectAsync<Currency>(x => x.Predefined != null, cancellationToken: Ct)).Select(element => element.Id));
        }
        finally
        {
            await NameAsync(session, gone.Id, null);
            await session.DeleteAsync<Currency>(gone.Id, cancellationToken: Ct);
        }
    }

    [Fact]
    public async Task A_second_session_waits_for_the_first_and_writes_nothing_twice()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = CreateStore();

        // The table as the script makes it: both sessions find every predefined element absent.
        await DropAsync("\"cat\".\"currencies\"");
        await CreateTablesAsync(store);
        await using var first = await store.OpenSessionAsync(Ct);
        await using var second = await store.OpenSessionAsync(Ct);

        // The lock lives until the transaction ends: the first session holds it with its transaction left open.
        await first.BeginTransactionAsync(cancellationToken: Ct);
        await first.WritePredefinedAsync(Ct);
        using var writes = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var waiting = second.WritePredefinedAsync(writes.Token);
        try
        {
            await WaitUntilWaitingAsync();
            Assert.False(waiting.IsCompleted);

            await first.CommitAsync(Ct);
            await waiting.WaitAsync(TimeSpan.FromSeconds(10), Ct);
        }
        finally
        {
            // Whatever the test saw, the write ends here: a session disposed under a write still running races the closing of its connection, and the desync of that race would hide the failure of the test.
            await TestSupport.EndAsync(writes, waiting);
        }

        // The second session read what the first stored after its wait: the unique index of the names refused nothing.
        Assert.Equal(
            ["Eur", "Usd"],
            (await second.SelectAsync<Currency>(x => x.Predefined != null, cancellationToken: Ct)).Select(element => element.Predefined));
    }

    [Fact]
    public async Task The_write_follows_the_transaction_of_the_caller()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = CreateStore();
        await DropAsync("\"cat\".\"currencies\"");
        await CreateTablesAsync(store);
        await using var connection = new NpgsqlConnection(fixture.ConnectionString);
        await connection.OpenAsync(Ct);

        await using (var rolledBack = await connection.BeginTransactionAsync(Ct))
        {
            await using var session = await store.OpenSessionAsync(connection, rolledBack);
            await session.WritePredefinedAsync(Ct);
            await rolledBack.RollbackAsync(Ct);
        }

        await using var committed = await connection.BeginTransactionAsync(Ct);
        await using (var session = await store.OpenSessionAsync(connection, committed))
        {
            await session.WritePredefinedAsync(Ct);
        }

        await committed.CommitAsync(Ct);

        await using var reader = await store.OpenSessionAsync(Ct);
        Assert.Equal(
            ["Eur", "Usd"],
            (await reader.SelectAsync<Currency>(x => x.Predefined != null, cancellationToken: Ct)).Select(element => element.Predefined));
    }

    [Fact]
    public async Task A_declared_code_that_is_stored_already_refuses_the_element_and_its_level_as_a_set_is_refused()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = CreateStore();
        await DropAsync("\"cat\".\"currencies\"");
        await CreateTablesAsync(store);
        await using var session = await store.OpenSessionAsync(Ct);

        // The table as the script makes it, with a code of a declaration taken by an element of the application.
        var taken = new Currency { Code = "USD", Description = "Taken" };
        await session.InsertAsync(taken, Ct);

        var error = await Assert.ThrowsAsync<CatalogWriteException>(() => session.WritePredefinedAsync(Ct));

        var refused = Assert.Single(error.Refused);
        Assert.Equal("Usd", refused.Element!.Predefined);
        Assert.Contains("is not unique in the catalog 'currencies'", refused.Reason);

        // A level is written as a whole: the element that passes is not written without the one that is refused.
        Assert.Equal(["Taken"], (await session.SelectAsync<Currency>(cancellationToken: Ct)).Select(element => element.Description));

        // With the code free again, the write goes.
        await session.DeleteAsync<Currency>(taken.Id, cancellationToken: Ct);
        await session.WritePredefinedAsync(Ct);

        Assert.Equal(
            ["Eur", "Usd"],
            (await session.SelectAsync<Currency>(x => x.Predefined != null, cancellationToken: Ct)).Select(element => element.Predefined));
    }

    [Fact]
    public async Task A_table_made_before_the_column_of_the_names_serves_a_catalog_that_declares_none_as_before()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await MakeOldTablesAsync();
        await using var store = new InfobaseStore(options => options
            .WithConnectionString(fixture.ConnectionString)
            .Catalog<Plain>());
        try
        {
            await store.EnsureCreatedAsync(Ct);

            // The script adds nothing to a table that exists, and nothing it runs stands on the column.
            Assert.Equal(0L, await ScalarAsync<long>(ColumnOfNames("predef_plain")));
            await using var session = await store.OpenSessionAsync(Ct);
            var element = new Plain { Code = Code(), Description = "Plain" };
            await session.InsertAsync(element, Ct);

            Assert.Equal("Plain", (await session.GetAsync<Plain>(element.Id, Ct))!.Description);
        }
        finally
        {
            await DropAsync("\"cat\".\"predef_plain\"");
        }
    }

    [Fact]
    public async Task A_catalog_that_gets_predefined_elements_on_a_table_made_before_the_column_waits_for_the_column()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await MakeOldTablesAsync();
        await using var store = new InfobaseStore(options => options
            .WithConnectionString(fixture.ConnectionString)
            .Catalog<Declared>());
        try
        {
            // The index of the names stands on the column, and nothing alters a table: the script is refused, and adds nothing.
            var refused = await Assert.ThrowsAsync<PostgresException>(() => store.EnsureCreatedAsync(Ct));

            Assert.Equal("42703", refused.SqlState);
            Assert.Contains("column \"predefined\" does not exist", refused.Message);
            Assert.Equal(0L, await ScalarAsync<long>(IndexOfNames("predef_declared")));

            // The application adds the column alone: the script makes the index then, and the write stores what is absent.
            await ExecuteAsync("ALTER TABLE \"cat\".\"predef_declared\" ADD COLUMN \"predefined\" text");
            await store.EnsureCreatedAsync(Ct);
            await using var session = await store.OpenSessionAsync(Ct);

            Assert.Equal(1L, await ScalarAsync<long>(IndexOfNames("predef_declared")));
            Assert.Equal("Main", (await session.GetPredefinedAsync<Declared>(nameof(Declared.Main), Ct))!.Predefined);
        }
        finally
        {
            await DropAsync("\"cat\".\"predef_declared\"");
        }
    }

    // A store with the catalogs that declare predefined elements and one that declares none.
    private InfobaseStore CreateStore() => new(options => options
        .WithConnectionString(fixture.ConnectionString)
        .Catalog<Country>()
        .Catalog<Currency>()
        .Catalog<Category>()
        .Catalog<Vehicle>()
        .Catalog<Wheel>());

    // The same store, its tables created and its predefined elements written.
    private async Task<InfobaseStore> CreateStoreAsync()
    {
        var store = CreateStore();
        await store.EnsureCreatedAsync(Ct);
        return store;
    }

    // The tables as the script makes them, without a predefined element written: the script alone, and not EnsureCreatedAsync.
    private async Task CreateTablesAsync(InfobaseStore store)
    {
        await using var connection = new NpgsqlConnection(fixture.ConnectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(store.Sql.CreateScript(), connection);
        await command.ExecuteNonQueryAsync(Ct);
    }

    private async Task DropAsync(params string[] tables)
    {
        await using var connection = new NpgsqlConnection(fixture.ConnectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand("DROP TABLE IF EXISTS " + string.Join(", ", tables), connection);
        await command.ExecuteNonQueryAsync(Ct);
    }

    // The tables of Plain and Declared as the script made them before the column of the names, which nothing alters.
    private async Task MakeOldTablesAsync()
    {
        await DropAsync("\"cat\".\"predef_plain\"", "\"cat\".\"predef_declared\"");
        await ExecuteAsync("""
            CREATE SCHEMA IF NOT EXISTS "cat";
            CREATE TABLE "cat"."predef_plain" (
                "id" uuid NOT NULL,
                "code" varchar(4),
                "description" varchar(150),
                "deletion_mark" boolean NOT NULL,
                CONSTRAINT "pk_predef_plain" PRIMARY KEY ("id")
            );
            CREATE TABLE "cat"."predef_declared" (
                "id" uuid NOT NULL,
                "code" varchar(4),
                "description" varchar(150),
                "deletion_mark" boolean NOT NULL,
                CONSTRAINT "pk_predef_declared" PRIMARY KEY ("id")
            )
            """);
    }

    private async Task ExecuteAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(fixture.ConnectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(Ct);
    }

    private async Task<T> ScalarAsync<T>(string sql)
    {
        await using var connection = new NpgsqlConnection(fixture.ConnectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        return (T)(await command.ExecuteScalarAsync(Ct))!;
    }

    private static string ColumnOfNames(string table) =>
        $"SELECT count(*) FROM information_schema.columns WHERE table_schema = 'cat' AND table_name = '{table}' AND column_name = 'predefined'";

    private static string IndexOfNames(string table) =>
        $"SELECT count(*) FROM pg_indexes WHERE schemaname = 'cat' AND tablename = '{table}' AND indexname = 'ux_{table}_predef'";

    /// <summary>
    /// Waits until a backend waits for the lock of the predefined elements of a catalog, or fails ten seconds later.
    /// </summary>
    private async Task WaitUntilWaitingAsync()
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        await using var connection = new NpgsqlConnection(fixture.ConnectionString);
        await connection.OpenAsync(timeout.Token);
        while (true)
        {
            await using var waiting = new NpgsqlCommand(
                "SELECT count(*) FROM pg_stat_activity WHERE \"wait_event_type\" = 'Lock' AND \"query\" LIKE 'SELECT pg_advisory_xact_lock%' AND \"query\" LIKE '%predefined%'",
                connection);
            if ((long)(await waiting.ExecuteScalarAsync(timeout.Token))! >= 1)
            {
                return;
            }

            await Task.Delay(50, timeout.Token);
        }
    }

    // A code of the 4 characters the catalog takes, unlike any of another run.
    private static string Code() => Guid.NewGuid().ToString("N")[..4].ToUpperInvariant();

    // What the SQL of the application can do and the library refuses: give a row the name of a predefined element, or take it away.
    private static async Task NameAsync(InfobaseSession session, Guid element, string? name)
    {
        await using var command = new NpgsqlCommand("UPDATE \"cat\".\"currencies\" SET \"predefined\" = $1 WHERE \"id\" = $2", session.Connection);
        command.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Text, Value = (object?)name ?? DBNull.Value });
        command.Parameters.AddWithValue(element);
        await command.ExecuteNonQueryAsync(Ct);
    }

    // What the SQL of the application can do and the library refuses: a predefined wheel under a vehicle that is not predefined.
    private static async Task OwnAsync(InfobaseSession session, Guid wheel, Guid owner)
    {
        await using var command = new NpgsqlCommand("UPDATE \"cat\".\"wheels\" SET \"owner\" = $1 WHERE \"id\" = $2", session.Connection);
        command.Parameters.AddWithValue(owner);
        command.Parameters.AddWithValue(wheel);
        await command.ExecuteNonQueryAsync(Ct);
    }

    // A catalog that declares no predefined element, on a table of its own.
    [Catalog("predef_plain", CodeLength = 4)]
    private sealed class Plain : CatalogElement
    {
    }

    // A catalog that declares one, on a table of its own.
    [Catalog("predef_declared", CodeLength = 4)]
    private sealed class Declared : CatalogElement
    {
        [Predefined]
        public static Declared Main => new() { Code = "MAIN", Description = "Main" };
    }
}
