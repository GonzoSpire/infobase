using Infobase.Catalogs;
using Infobase.IntegrationTests.Support;
using Infobase.Registers;
using Infobase.Tests.Samples;
using Npgsql;

namespace Infobase.IntegrationTests;

// A reference is a field of the type Ref<TElement>. Where the store checks them, a write is refused while a reference names no stored element, and UsedByAsync answers what refers to an element.
// Every test refers to elements of its own: the tables are shared with the other tests and with the earlier runs.
[Collection(PostgresFixture.CollectionName)]
public sealed class ReferenceTests(PostgresFixture fixture)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Code(int length) => Guid.NewGuid().ToString("N").ToUpperInvariant()[..length];

    private static (bool IsRegister, string Name, string Field, long Count) Use(ElementUse use) => (use.IsRegister, use.Name, use.Field, use.Count);

    [Fact]
    public async Task A_set_whose_record_refers_to_no_stored_element_is_refused_and_the_records_and_the_totals_stay()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore(checkReferences: true);
        await using var session = await store.OpenSessionAsync(Ct);
        var partner = new Partner { Code = Code(9), Description = "Acme" };
        await session.InsertAsync(partner, Ct);
        var missing = Guid.NewGuid();

        var set = new RegisterSet<PartnerStockMovement>
        {
            Recorder = Guid.NewGuid(),
            Period = store.Local(2031, 5, 6),
            Records = { new PartnerStockMovement { Movement = MovementType.Income, Partner = partner, Quantity = 5m } },
        };
        await session.WriteAsync(set, Ct);

        // The set of the recorder is written again, with a record that names no stored element.
        set.Records.Clear();
        set.Records.Add(new PartnerStockMovement { Movement = MovementType.Income, Partner = partner, Quantity = 100m });
        set.Records.Add(new PartnerStockMovement { Movement = MovementType.Income, Partner = missing, Quantity = 1m });

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => session.WriteAsync(set, Ct));

        Assert.Equal(
            $"Nothing was written to the register 'partner_stock': the dimension 'Partner' of its records names the element '{missing}' "
            + "of the catalog 'partners', which is not stored.",
            error.Message);

        // The references are read before anything is written: the records of the recorder and the totals are as they were.
        Assert.Equal(5m, Assert.Single(await session.RecordsAsync<PartnerStockMovement>(x => x.Recorder == set.Recorder, Ct)).Quantity);
        Assert.Equal(5m, Assert.Single(await session.BalanceAsync<PartnerStockMovement>(store.Local(2031, 5, 7), x => x.Partner == partner, cancellationToken: Ct)).Quantity);
    }

    [Fact]
    public async Task A_set_that_names_several_elements_no_one_of_which_is_stored_is_refused_with_one_sentence_that_names_them()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore(checkReferences: true);
        await using var session = await store.OpenSessionAsync(Ct);
        var day = store.Local(2031, 5, 6);

        // A discount per element named, each for its own key.
        RegisterSet<Discount> Set(params Guid[] nomenclatures)
        {
            var set = new RegisterSet<Discount>();
            set.Records.AddRange(nomenclatures.Select(id => new Discount { Period = day, Nomenclature = id, Percent = 1m }));
            return set;
        }

        // Two elements are named in the sentence, in order, and nothing is counted after them.
        var two = new[] { Guid.NewGuid(), Guid.NewGuid() }.Order().ToArray();
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => session.WriteAsync(Set(two), Ct));

        Assert.Equal(
            $"Nothing was written to the register 'discounts': the dimension 'Nomenclature' of its records names 2 elements of the catalog 'nomenclature' which are not stored: "
            + $"'{two[0]}', '{two[1]}'.",
            error.Message);

        // Past the tenth the sentence counts the rest: they are the same refusal over again.
        var twelve = Enumerable.Range(0, 12).Select(_ => Guid.NewGuid()).Order().ToArray();
        error = await Assert.ThrowsAsync<InvalidOperationException>(() => session.WriteAsync(Set(twelve), Ct));

        Assert.Equal(
            $"Nothing was written to the register 'discounts': the dimension 'Nomenclature' of its records names 12 elements of the catalog 'nomenclature' which are not stored: "
            + string.Join(", ", twelve.Take(10).Select(id => $"'{id}'")) + " and 2 more.",
            error.Message);
    }

    [Fact]
    public async Task The_empty_reference_and_a_null_reference_name_no_element_and_are_written()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore(checkReferences: true);
        await using var session = await store.OpenSessionAsync(Ct);
        var nomenclature = new Nomenclature { Code = Code(11), Description = "Lens" };
        await session.InsertAsync(nomenclature, Ct);
        var day = store.Local(2031, 5, 6);
        var recorder = Guid.NewGuid();

        await session.WriteAsync(new RegisterSet<PartnerStockMovement>
        {
            Recorder = recorder,
            Period = day,
            Records = { new PartnerStockMovement { Movement = MovementType.Income, Partner = Ref<Partner>.Empty, Quantity = 1m } },
        }, Ct);
        await session.WriteAsync(new RegisterSet<Discount>
        {
            Records =
            {
                new Discount { Period = day, Nomenclature = nomenclature, Percent = 10m, Currency = null },
                new Discount { Period = day.AddDays(1), Nomenclature = nomenclature, Percent = 20m, Currency = Ref<Currency>.Empty },
            },
        }, Ct);

        // An earlier run leaves its record behind: this one is told from it by its recorder.
        Assert.Equal(Ref<Partner>.Empty, Assert.Single(await session.RecordsAsync<PartnerStockMovement>(x => x.Recorder == recorder && x.Partner == Ref<Partner>.Empty, Ct)).Partner);
        Assert.Equal(
            [null, (Ref<Currency>?)Ref<Currency>.Empty],
            (await session.RecordsAsync<Discount>(x => x.Nomenclature == nomenclature, Ct)).OrderBy(discount => discount.Percent).Select(discount => discount.Currency).ToArray());
    }

    [Fact]
    public async Task Without_the_check_a_write_does_not_look_at_the_references()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore();
        await using var session = await store.OpenSessionAsync(Ct);
        var missing = Guid.NewGuid();

        await session.WriteAsync(new RegisterSet<PartnerStockMovement>
        {
            Recorder = Guid.NewGuid(),
            Period = store.Local(2031, 5, 6),
            Records = { new PartnerStockMovement { Movement = MovementType.Income, Partner = missing, Quantity = 1m } },
        }, Ct);
        var deal = new Deal { Code = Code(5), Description = "Big", Partner = missing };
        await session.InsertAsync(deal, Ct);

        Assert.Equal(missing, Assert.Single(await session.RecordsAsync<PartnerStockMovement>(x => x.Partner == missing, Ct)).Partner.Id);
        Assert.Equal(missing, (await session.GetAsync<Deal>(deal.Id, Ct))!.Partner.Id);
    }

    [Fact]
    public async Task An_element_whose_requisite_names_no_stored_element_is_refused_by_an_insert_and_by_an_update()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore(checkReferences: true);
        await using var session = await store.OpenSessionAsync(Ct);
        var partner = new Partner { Code = Code(9), Description = "Acme" };
        await session.InsertAsync(partner, Ct);
        var missing = Guid.NewGuid();

        var refused = new Deal { Code = Code(5), Description = "Big", Partner = missing };
        var notInserted = await Assert.ThrowsAsync<InvalidOperationException>(() => session.InsertAsync(refused, Ct));
        Assert.Equal(
            $"The requisite 'Partner' of the element '{refused.Id}' names the element '{missing}' of the catalog 'partners', which is not stored.",
            notInserted.Message);
        Assert.Null(await session.GetAsync<Deal>(refused.Id, Ct));

        // The empty reference names no element, and is written as it is.
        var empty = new Deal { Code = Code(5), Description = "None", Partner = Ref<Partner>.Empty };
        await session.InsertAsync(empty, Ct);
        Assert.Equal(Ref<Partner>.Empty, (await session.GetAsync<Deal>(empty.Id, Ct))!.Partner);

        var deal = new Deal { Code = Code(5), Description = "Big", Partner = partner };
        await session.InsertAsync(deal, Ct);

        deal.Partner = missing;
        var notUpdated = await Assert.ThrowsAsync<InvalidOperationException>(() => session.UpdateAsync(deal, Ct));

        Assert.Equal(
            $"The requisite 'Partner' of the element '{deal.Id}' names the element '{missing}' of the catalog 'partners', which is not stored.",
            notUpdated.Message);
        Assert.Equal(partner.Id, (await session.GetAsync<Deal>(deal.Id, Ct))!.Partner.Id);
    }

    [Fact]
    public async Task A_set_with_an_element_whose_reference_names_no_stored_element_is_refused_as_a_whole_and_the_transaction_stays_usable()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore(checkReferences: true);
        await using var session = await store.OpenSessionAsync(Ct);
        var partner = new Partner { Code = Code(9), Description = "Acme" };
        await session.InsertAsync(partner, Ct);
        var missing = Guid.NewGuid();
        var good = new Deal { Code = Code(5), Description = "Good", Partner = partner };
        var bad = new Deal { Code = Code(5), Description = "Bad", Partner = missing };

        await session.BeginTransactionAsync(cancellationToken: Ct);
        var refused = await Assert.ThrowsAsync<CatalogWriteException>(() => session.InsertManyAsync([good, bad], Ct));

        var element = Assert.Single(refused.Refused);
        Assert.Equal(bad.Id, element.Id);
        Assert.Equal(
            $"The requisite 'Partner' of the element '{bad.Id}' names the element '{missing}' of the catalog 'partners', which is not stored.",
            element.Reason);
        Assert.Null(await session.GetAsync<Deal>(good.Id, Ct));

        // The statement raised nothing: the transaction of the caller goes on, and writes.
        var later = new Deal { Code = Code(5), Description = "Later", Partner = partner };
        await session.InsertAsync(later, Ct);
        await session.CommitAsync(Ct);

        Assert.NotNull(await session.GetAsync<Deal>(later.Id, Ct));
    }

    [Fact]
    public async Task An_update_of_a_set_is_refused_as_a_whole_when_a_reference_of_one_element_names_no_stored_element()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore(checkReferences: true);
        await using var session = await store.OpenSessionAsync(Ct);
        var partner = new Partner { Code = Code(9), Description = "Acme" };
        await session.InsertAsync(partner, Ct);
        var first = new Deal { Code = Code(5), Description = "First", Partner = partner };
        var second = new Deal { Code = Code(5), Description = "Second", Partner = partner };
        await session.InsertManyAsync([first, second], Ct);

        first.Description = "Changed";
        second.Partner = Guid.NewGuid();
        var refused = await Assert.ThrowsAsync<CatalogWriteException>(() => session.UpdateManyAsync([first, second], Ct));

        Assert.Equal(second.Id, Assert.Single(refused.Refused).Id);
        Assert.Equal("First", (await session.GetAsync<Deal>(first.Id, Ct))!.Description);
        Assert.Equal(partner.Id, (await session.GetAsync<Deal>(second.Id, Ct))!.Partner.Id);
    }

    [Fact]
    public async Task What_refers_to_an_element_is_answered_per_field_with_how_many_rows()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore(checkReferences: true);
        await using var session = await store.OpenSessionAsync(Ct);
        var partner = new Partner { Code = Code(9), Description = "Acme" };
        var nomenclature = new Nomenclature { Code = Code(11), Description = "Lens" };
        var currency = new Currency { Code = Code(3), Description = "Dollar" };
        await session.InsertAsync(partner, Ct);
        await session.InsertAsync(nomenclature, Ct);
        await session.InsertAsync(currency, Ct);

        Assert.Empty(await session.UsedByAsync<Partner>(partner.Id, Ct));

        await session.InsertManyAsync(
        [
            new Deal { Code = Code(5), Description = "One", Partner = partner, Currency = currency },
            new Deal { Code = Code(5), Description = "Two", Partner = partner },
        ], Ct);
        await session.WriteAsync(new RegisterSet<PartnerStockMovement>
        {
            Recorder = Guid.NewGuid(),
            Period = store.Local(2031, 5, 6),
            Records =
            {
                new PartnerStockMovement { Movement = MovementType.Income, Partner = partner, Quantity = 1m },
                new PartnerStockMovement { Movement = MovementType.Income, Partner = partner, Quantity = 2m },
            },
        }, Ct);
        await session.WriteAsync(new RegisterSet<Discount>
        {
            Records = { new Discount { Period = store.Local(2031, 5, 6), Nomenclature = nomenclature, Percent = 10m, Currency = currency } },
        }, Ct);

        Assert.Equal(
            [
                (false, "deals", "Partner", 2L),
                (true, "partner_stock", "Partner", 2L),
            ],
            (await session.UsedByAsync<Partner>(partner.Id, Ct)).Select(Use).ToArray());
        Assert.Equal([(true, "discounts", "Nomenclature", 1L)], (await session.UsedByAsync<Nomenclature>(nomenclature.Id, Ct)).Select(Use).ToArray());
        Assert.Equal(
            [(false, "deals", "Currency", 1L), (true, "discounts", "Currency", 1L)],
            (await session.UsedByAsync<Currency>(currency.Id, Ct)).Select(Use).ToArray());

        // The reader works where the store checks no reference.
        await using var plain = fixture.CreateStore();
        await using var plainSession = await plain.OpenSessionAsync(Ct);
        Assert.Equal(
            [(false, "deals", "Partner", 2L), (true, "partner_stock", "Partner", 2L)],
            (await plainSession.UsedByAsync<Partner>(partner.Id, Ct)).Select(Use).ToArray());

        // A delete does not look at what refers to an element: the references stay, and still answer.
        await session.DeleteAsync<Partner>(partner.Id, cancellationToken: Ct);
        Assert.Equal(
            [(false, "deals", "Partner", 2L), (true, "partner_stock", "Partner", 2L)],
            (await session.UsedByAsync<Partner>(partner.Id, Ct)).Select(Use).ToArray());
    }

    [Fact]
    public async Task The_empty_reference_is_referred_to_by_nothing()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore();
        await using var session = await store.OpenSessionAsync(Ct);

        // Records hold the empty reference, written by the other tests: it names no element, so nothing refers to it.
        Assert.Empty(await session.UsedByAsync<Partner>(Guid.Empty, Ct));
    }

    [Fact]
    public async Task The_elements_of_a_set_do_not_refer_to_one_another()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = new InfobaseStore(options => options
            .WithConnectionString(fixture.ConnectionString)
            .WithReferenceChecks()
            .Catalog<Link>());
        await store.EnsureCreatedAsync(Ct);
        await using var session = await store.OpenSessionAsync(Ct);
        var stored = new Link { Code = Code(4), Description = "Stored" };
        await session.InsertAsync(stored, Ct);

        // A reference to an element that is stored goes; one to an element of the same set does not: the set is written as one, and nothing of it is stored meanwhile.
        // The element of the set is given its id by hand: an element gets the id of its row from an insert, and until then it has the empty one, which is the empty reference.
        var underStored = new Link { Id = Guid.NewGuid(), Code = Code(4), Description = "Under the stored one", Previous = stored };
        var next = new Link { Code = Code(4), Description = "Next", Previous = underStored };
        var refused = await Assert.ThrowsAsync<CatalogWriteException>(() => session.InsertManyAsync([underStored, next], Ct));

        Assert.Equal(next.Id, Assert.Single(refused.Refused).Id);
        Assert.Null(await session.GetAsync<Link>(underStored.Id, Ct));
    }

    [Fact]
    public async Task A_predefined_element_refers_to_a_predefined_element_of_a_catalog_written_before_it_alone()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");

        // A declaration is refused when it is written, and an earlier run leaves both stored: the tables go first, and EnsureCreatedAsync makes them again.
        await DropAsync("\"cat\".\"rate_bases\"", "\"cat\".\"base_currencies\"");

        // The catalogs are written in the order of the model, after their owners: one that comes first is not stored while the declaration that refers to it is written.
        await using (var referredLast = new InfobaseStore(options => options
            .WithConnectionString(fixture.ConnectionString)
            .WithReferenceChecks()
            .Catalog<RateBase>()
            .Catalog<BaseCurrency>()))
        {
            var error = await Assert.ThrowsAsync<CatalogWriteException>(() => referredLast.EnsureCreatedAsync(Ct));

            Assert.Equal("rate_bases", error.CatalogName);
            Assert.Contains($"names the element '{BaseCurrency.MoneyId}' of the catalog 'base_currencies', which is not stored.", Assert.Single(error.Refused).Reason);
        }

        await using var referredFirst = new InfobaseStore(options => options
            .WithConnectionString(fixture.ConnectionString)
            .WithReferenceChecks()
            .Catalog<BaseCurrency>()
            .Catalog<RateBase>());
        await referredFirst.EnsureCreatedAsync(Ct);
        await using var session = await referredFirst.OpenSessionAsync(Ct);

        Assert.Equal(new Ref<BaseCurrency>(BaseCurrency.MoneyId), (await session.GetPredefinedAsync<RateBase>(nameof(RateBase.Default), Ct))!.Currency);
    }

    private async Task DropAsync(params string[] tables)
    {
        await using var connection = new NpgsqlConnection(fixture.ConnectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand("DROP TABLE IF EXISTS " + string.Join(", ", tables), connection);
        await command.ExecuteNonQueryAsync(Ct);
    }

    // A catalog whose elements refer to one another.
    [Catalog("chains", CodeLength = 4)]
    private sealed class Link : CatalogElement
    {
        [Requisite]
        public Ref<Link>? Previous { get; set; }
    }

    [Catalog("base_currencies", CodeLength = 3)]
    private sealed class BaseCurrency : CatalogElement
    {
        public static readonly Guid MoneyId = Guid.Parse("6f1a4c2e-8b3d-4e5f-9a7b-1c2d3e4f5a6b");

        [Predefined]
        public static BaseCurrency Money => new() { Id = MoneyId, Code = "MNY", Description = "Money" };
    }

    // A predefined element that refers, by the id of its declaration, to a predefined element of another catalog.
    [Catalog("rate_bases", CodeLength = 3)]
    private sealed class RateBase : CatalogElement
    {
        [Requisite]
        public Ref<BaseCurrency> Currency { get; set; }

        [Predefined]
        public static RateBase Default => new() { Code = "DEF", Description = "Default", Currency = BaseCurrency.Money };
    }
}
