using System.Data;
using Infobase.Catalogs;
using Infobase.IntegrationTests.Support;
using Infobase.Tests.Samples;
using Npgsql;
using Xunit;

namespace Infobase.IntegrationTests;

// The autonumbering against PostgreSQL. The tables are shared with the other tests and with the
// earlier runs on one server: a test numbers in a series of its own, an owner or a parent it
// created, or under a prefix no other test uses.
[Collection(PostgresFixture.CollectionName)]
public sealed class CatalogAutonumberingTests(PostgresFixture fixture)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task An_element_written_without_a_code_gets_the_next_one_of_its_series_and_the_code_is_set_on_it()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore();
        await using var session = await store.OpenSessionAsync(Ct);
        var owner = await OwnerAsync(session);
        var first = new Unit { Owner = owner, Description = "pcs", Factor = 1m };
        var second = new Unit { Owner = owner, Description = "box", Factor = 10m };

        await session.InsertAsync(first, Ct);
        await session.InsertAsync(second, Ct);

        Assert.Equal("00001", first.Code);
        Assert.Equal("00002", second.Code);
        var stored = await session.GetAsync<Unit>(second.Id, Ct);
        Assert.Equal("00002", stored!.Code);
        Assert.Equal(10m, stored.Factor);
        Assert.Equal(stored.Version, second.Version);
    }

    [Fact]
    public async Task The_numbering_goes_past_a_code_given_by_hand()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore();
        await using var session = await store.OpenSessionAsync(Ct);
        var owner = await OwnerAsync(session);
        var low = new Unit { Owner = owner, Code = "00007", Description = "Given" };
        var after = new Unit { Owner = owner, Description = "Numbered" };
        var high = new Unit { Owner = owner, Code = "00030", Description = "Given" };
        var unpadded = new Unit { Owner = owner, Code = "9", Description = "Given" };
        var next = new Unit { Owner = owner, Description = "Numbered" };

        await session.InsertAsync(low, Ct);
        await session.InsertAsync(after, Ct);
        await session.InsertAsync(high, Ct);
        await session.InsertAsync(unpadded, Ct);
        await session.InsertAsync(next, Ct);

        Assert.Equal("00008", after.Code);

        // The unpadded code is of another form: it is no number to go past, and it is no code the numbering can give either.
        Assert.Equal("00031", next.Code);
        Assert.Equal(next.Code, (await session.FindByCodeAsync<Unit>(next.Code!, owner: owner, cancellationToken: Ct))!.Code);
        Assert.Equal("9", (await session.FindByCodeAsync<Unit>("9", owner: owner, cancellationToken: Ct))!.Code);
    }

    [Fact]
    public async Task The_number_of_a_deleted_element_is_taken_again_when_it_was_the_greatest()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore();
        await using var session = await store.OpenSessionAsync(Ct);
        var owner = await OwnerAsync(session);
        var first = new Unit { Owner = owner };
        var second = new Unit { Owner = owner };

        await session.InsertAsync(first, Ct);
        await session.InsertAsync(second, Ct);
        await session.DeleteAsync<Unit>(second.Id, cancellationToken: Ct);
        var again = new Unit { Owner = owner };
        await session.InsertAsync(again, Ct);

        Assert.Equal("00001", first.Code);
        Assert.Equal("00002", second.Code);
        Assert.Equal("00002", again.Code);
    }

    [Fact]
    public async Task A_rolled_back_transaction_gives_its_number_back()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore();
        await using var session = await store.OpenSessionAsync(Ct);
        var owner = await OwnerAsync(session);

        await session.BeginTransactionAsync(cancellationToken: Ct);
        var undone = new Unit { Owner = owner };
        await session.InsertAsync(undone, Ct);
        await session.RollbackAsync(Ct);
        var written = new Unit { Owner = owner };
        await session.InsertAsync(written, Ct);

        Assert.Equal("00001", undone.Code);
        Assert.Equal("00001", written.Code);
        Assert.Null(await session.GetAsync<Unit>(undone.Id, Ct));
    }

    [Fact]
    public async Task A_group_written_without_a_code_gets_one_too()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore();
        await using var session = await store.OpenSessionAsync(Ct);
        var token = Token(2);
        var group = new Division { Description = "Sales", IsGroup = true, CodePrefix = token };
        await session.InsertAsync(group, Ct);

        // The id of the group is set by its insert, and the element under it is numbered after the group.
        var element = new Division { Description = "North", Parent = group.Id, CodePrefix = token };
        await session.InsertAsync(element, Ct);

        Assert.Equal(token + "01", group.Code);
        Assert.Equal(token + "02", element.Code);
        Assert.Equal(group.Id, (await session.GetAsync<Division>(element.Id, Ct))!.Parent);
    }

    [Fact]
    public async Task A_prefix_is_followed_by_the_number_in_the_digits_the_code_has_left_and_is_a_numbering_of_its_own()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore();
        await using var session = await store.OpenSessionAsync(Ct);
        var prefix = Token(3);
        var other = Token(3);
        var given = new Warehouse { Code = prefix + "040", Description = "Given" };
        var after = new Warehouse { Description = "Numbered", CodePrefix = prefix };
        var elsewhere = new Warehouse { Description = "Numbered", CodePrefix = other };

        await session.InsertAsync(given, Ct);
        await session.InsertAsync(after, Ct);
        await session.InsertAsync(elsewhere, Ct);

        // Three digits are left after a prefix of three characters in a code of six.
        Assert.Equal(prefix + "041", after.Code);
        Assert.Equal(other + "001", elsewhere.Code);
    }

    [Fact]
    public async Task In_a_hierarchy_of_elements_the_root_and_every_parent_are_series_apart()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore();
        await using var session = await store.OpenSessionAsync(Ct);
        var prefix = Token(3);
        var first = new Project { Description = "First" };
        var second = new Project { Description = "Second" };
        var atRoot = new Project { Description = "Root", CodePrefix = prefix };
        await session.InsertManyAsync(new[] { first, second, atRoot }, Ct);

        // The ids of the parents are set by their insert.
        var underFirst = new Project { Description = "Under the first", Parent = first.Id };
        var underSecond = new Project { Description = "Under the second", Parent = second.Id };
        var againAtRoot = new Project { Description = "Root again", CodePrefix = prefix };
        await session.InsertManyAsync(new[] { underFirst, underSecond, againAtRoot }, Ct);

        // The root is one series among the others, told apart from the other runs by its prefix.
        Assert.Equal(prefix + "001", atRoot.Code);
        Assert.Equal(prefix + "002", againAtRoot.Code);
        Assert.Equal("000001", underFirst.Code);
        Assert.Equal("000001", underSecond.Code);
    }

    [Fact]
    public async Task A_code_of_another_form_above_the_numbered_ones_does_not_stop_the_numbering()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore();
        await using var session = await store.OpenSessionAsync(Ct);
        var owner = await OwnerAsync(session);
        var underIt = new Unit { Owner = owner };
        var pastIt = new Unit { Owner = owner };

        await session.InsertAsync(new Unit { Owner = owner, Code = "9" }, Ct);
        await session.InsertAsync(underIt, Ct);
        await session.InsertAsync(new Unit { Owner = owner, Code = "00005" }, Ct);
        await session.InsertAsync(pastIt, Ct);

        // The greatest code in the room of the prefix is the unpadded one: the write reads the greatest of its own form below it.
        Assert.Equal("00001", underIt.Code);
        Assert.Equal("00006", pastIt.Code);
    }

    [Fact]
    public async Task A_set_is_numbered_in_its_order_within_each_series_in_one_call()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore();
        await using var session = await store.OpenSessionAsync(Ct);
        var one = await OwnerAsync(session);
        var other = await OwnerAsync(session);
        Unit[] set =
        [
            new() { Owner = one, Description = "One, first" },
            new() { Owner = other, Description = "Other, first" },
            new() { Owner = one, Description = "One, second", Code = "00020" },
            new() { Owner = one, Description = "One, third" },
            new() { Owner = other, Description = "Other, second" },
        ];

        await session.InsertManyAsync(set, Ct);

        // The numbering of the set counts the code given by hand in it first, wherever it stands: no code the library gives can equal one given by hand in the same set.
        Assert.Equal(["00021", "00001", "00020", "00022", "00002"], set.Select(element => element.Code).ToArray());
        Assert.All(set, element => Assert.NotEqual(0L, element.Version));
    }

    [Fact]
    public async Task In_a_set_a_prefix_inside_the_room_of_another_is_numbered_past_the_codes_given_under_it()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore();
        await using var session = await store.OpenSessionAsync(Ct);
        var owner = await OwnerAsync(session);
        await session.InsertAsync(new Unit { Owner = owner, Code = "20001" }, Ct);

        // A prefix of digits has its room inside the room of no prefix: "20001" is the number 20001 without a prefix and 001 under "2".
        Unit[] set =
        [
            new() { Owner = owner, Description = "No prefix" },
            new() { Owner = owner, CodePrefix = "2", Description = "Prefix 2" },
            new() { Owner = owner, CodePrefix = "2", Description = "Prefix 2 again" },
            new() { Owner = owner, Description = "No prefix again" },
        ];

        await session.InsertManyAsync(set, Ct);

        // Each goes past what the set was given before it under either prefix: two codes the library gives in one set never meet on the index of the series.
        Assert.Equal(["20002", "20003", "20004", "20005"], set.Select(element => element.Code).ToArray());
        Assert.Equal(5, (await session.SelectByOwnerAsync<Unit>(owner, cancellationToken: Ct)).Count);
    }

    [Fact]
    public async Task An_element_that_cannot_be_numbered_is_refused_and_nothing_is_written()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore();
        await using var session = await store.OpenSessionAsync(Ct);
        var owner = await OwnerAsync(session);
        await session.InsertAsync(new Unit { Owner = owner, Code = "00009" }, Ct);

        // One digit is left after the prefix of four, and its one number is taken.
        var alone = new Unit { Owner = owner, CodePrefix = "0000", Description = "One too many" };
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => session.InsertAsync(alone, Ct));
        Assert.Equal($"The element '{alone.Id}' cannot be numbered among the elements of the owner '{owner}' in the catalog 'units': every number of 1 digit after the prefix '0000' is taken.", error.Message);
        Assert.Null(alone.Code);
        Assert.Null(await session.GetAsync<Unit>(alone.Id, Ct));

        Unit[] set =
        [
            new() { Owner = owner, Code = "00008", Description = "Given by hand" },
            new() { Owner = owner, CodePrefix = "0000", Description = "One too many" },
        ];
        var refused = await Assert.ThrowsAsync<CatalogWriteException>(() => session.InsertManyAsync(set, Ct));
        Assert.Equal([set[1].Id], refused.Refused.Select(element => element.Id).ToArray());
        Assert.Contains("cannot be numbered", refused.Refused[0].Reason);

        // The set is written as a whole: the unit given by hand is not written either.
        Assert.Equal("00009", Assert.Single(await session.SelectByOwnerAsync<Unit>(owner, cancellationToken: Ct)).Code);
    }

    [Fact]
    public async Task An_element_is_numbered_in_ReadCommitted_alone()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore();
        await using var session = await store.OpenSessionAsync(Ct);
        var owner = await OwnerAsync(session);

        await session.BeginTransactionAsync(IsolationLevel.RepeatableRead, Ct);
        var numbered = new Unit { Owner = owner };
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => session.InsertAsync(numbered, Ct));
        Assert.Contains(
            "The catalog 'units' has autonumbering, which reads the greatest code stored before it writes: "
            + "number its elements in a transaction of the isolation level ReadCommitted.",
            error.Message);

        // A code given by hand is written as in any catalog: it takes no lock and reads nothing.
        var given = new Unit { Owner = owner, Code = "00001" };
        await session.InsertAsync(given, Ct);
        await session.CommitAsync(Ct);

        Assert.Null(numbered.Code);
        Assert.Null(await session.GetAsync<Unit>(numbered.Id, Ct));
        Assert.Equal("00001", (await session.GetAsync<Unit>(given.Id, Ct))!.Code);
    }

    [Fact]
    public async Task Two_sessions_never_take_one_number_and_the_second_waits_for_the_first()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore();
        await using var first = await store.OpenSessionAsync(Ct);
        await using var second = await store.OpenSessionAsync(Ct);
        var owner = await OwnerAsync(first);

        // The lock of the series lives until the transaction ends: the first write holds it with its transaction open.
        await first.BeginTransactionAsync(cancellationToken: Ct);
        var held = new Unit { Owner = owner, Description = "Held" };
        await first.InsertAsync(held, Ct);
        var waited = new Unit { Owner = owner, Description = "Waiting" };
        using var writes = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var waiting = second.InsertAsync(waited, writes.Token);
        try
        {
            await WaitUntilWaitingAsync(first, 1);
            Assert.False(waiting.IsCompleted);

            await first.CommitAsync(Ct);
            await waiting;
        }
        finally
        {
            // Whatever the test saw, the write ends here: a session disposed under a write still running races the closing of its connection, and the desync of that race would hide the failure of the test.
            await TestSupport.EndAsync(writes, waiting);
        }

        Assert.Equal("00001", held.Code);
        Assert.Equal("00002", waited.Code);
    }

    [Fact]
    public async Task Two_sets_that_would_wait_for_each_other_lock_their_series_in_one_order_and_go_both()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore();
        await using var holding = await store.OpenSessionAsync(Ct);
        await using var one = await store.OpenSessionAsync(Ct);
        await using var other = await store.OpenSessionAsync(Ct);

        // Two ids in ascending order: the owners of the lesser and of the greater series, as every session sorts the series it locks.
        var owners = new[] { Guid.NewGuid(), Guid.NewGuid() }.OrderBy(id => id).ToArray();
        var (lesser, greater) = (owners[0], owners[1]);
        await holding.InsertManyAsync(new[] { new Nomenclature { Id = lesser, Code = Token(11) }, new Nomenclature { Id = greater, Code = Token(11) } }, Ct);

        // The third session holds the lesser series alone: both sets stop at it before they reach the greater one.
        await holding.BeginTransactionAsync(cancellationToken: Ct);
        await holding.InsertAsync(new Unit { Owner = lesser }, Ct);
        Unit[] ascending = [new() { Owner = lesser }, new() { Owner = greater }];
        Unit[] descending = [new() { Owner = greater }, new() { Owner = lesser }];
        using var writes = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var firstSet = one.InsertManyAsync(ascending, writes.Token);
        var secondSet = other.InsertManyAsync(descending, writes.Token);
        try
        {
            await WaitUntilWaitingAsync(holding, 2);

            // Both lock the lesser series first: when it is released, one goes after the other. Each starting from the series it has in front of it would make them wait for each other.
            await holding.CommitAsync(Ct);
            await firstSet;
            await secondSet;
        }
        finally
        {
            // Whatever the test saw, both sets end here: a session disposed under a set still running races the closing of its connection, and the desync of that race would hide the failure of the test.
            await TestSupport.EndAsync(writes, firstSet, secondSet);
        }

        // Each series got its two numbers in a row, whichever of the sets went first.
        var codes = ascending.Concat(descending).GroupBy(element => element.Owner!.Value).ToDictionary(group => group.Key, group => group.Select(element => element.Code).Order().ToArray());
        Assert.Equal(["00002", "00003"], codes[lesser]);
        Assert.Equal(["00001", "00002"], codes[greater]);
    }

    // A nomenclature to own the units of a test: a series of codes is the owner's alone.
    private static async Task<Guid> OwnerAsync(InfobaseSession session)
    {
        var nomenclature = new Nomenclature { Code = Token(11), Description = "Units" };
        await session.InsertAsync(nomenclature, Ct);
        return nomenclature.Id;
    }

    // A code, or a prefix of a code, of a length with a random start: unique over the runs on one server.
    private static string Token(int length) => Guid.NewGuid().ToString("N")[..length].ToUpperInvariant();

    /// <summary>
    /// Waits until as many backends as given wait for the lock of a code series, or fails ten
    /// seconds later: the tests of two sessions start their writes together and go on when both wait.
    /// </summary>
    private static async Task WaitUntilWaitingAsync(InfobaseSession session, int count)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        while (true)
        {
            await using var waiting = new NpgsqlCommand(
                "SELECT count(*) FROM pg_stat_activity WHERE \"wait_event_type\" = 'Lock' AND \"query\" LIKE 'SELECT pg_advisory_xact_lock%'",
                session.Connection);
            if ((long)(await waiting.ExecuteScalarAsync(timeout.Token))! >= count)
            {
                return;
            }

            await Task.Delay(50, timeout.Token);
        }
    }
}
