using System.Data;
using System.Linq.Expressions;
using Infobase.Catalogs;
using Infobase.IntegrationTests.Support;
using Infobase.Tests.Samples;
using Npgsql;
using Xunit;

namespace Infobase.IntegrationTests;

// Every test shares its tables with the others and with the earlier runs: a test keeps to the
// elements it created itself, and its codes start with a random prefix.
[Collection(PostgresFixture.CollectionName)]
public sealed class CatalogTests(PostgresFixture fixture)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task An_inserted_element_gets_its_id_and_is_read_back_with_its_requisites()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore();
        await using var session = await store.OpenSessionAsync(Ct);
        var unit = Guid.NewGuid();
        var element = new Nomenclature { Code = Code(11), Description = "Lens", Article = "A-1", DefaultUnit = unit, Service = true };

        await session.InsertAsync(element, Ct);
        var stored = await session.GetAsync<Nomenclature>(element.Id, Ct);

        // The tables are shared: what has a requisite the other tests count goes again.
        await session.DeleteAsync<Nomenclature>(element.Id, cancellationToken: Ct);

        Assert.NotEqual(Guid.Empty, element.Id);
        Assert.Equal(element.Code, stored!.Code);
        Assert.Equal("Lens", stored.Description);
        Assert.Equal("A-1", stored.Article);
        Assert.Equal(unit, stored.DefaultUnit);
        Assert.True(stored.Service);
        Assert.False(stored.DeletionMark);
        Assert.False(stored.IsGroup);
        Assert.Null(stored.Parent);
        Assert.Null(stored.Owner);
    }

    [Fact]
    public async Task An_element_with_the_id_of_a_stored_one_is_refused()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore();
        await using var session = await store.OpenSessionAsync(Ct);
        var first = new Country { Description = "First" };
        await session.InsertAsync(first, Ct);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => session.InsertAsync(new Country { Id = first.Id, Description = "Second" }, Ct));

        Assert.Contains($"'{first.Id}' is already stored in the catalog 'countries'", error.Message);
        Assert.Equal("First", (await session.GetAsync<Country>(first.Id, Ct))!.Description);
    }

    [Fact]
    public async Task An_update_changes_the_element_and_leaves_the_deletion_mark_alone()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore();
        await using var session = await store.OpenSessionAsync(Ct);
        var element = new Country { Description = "Belorussia" };
        await session.InsertAsync(element, Ct);
        await session.SetDeletionMarkAsync<Country>(element.Id, cancellationToken: Ct);

        // A mark writes the row, so the element as inserted is of another version now: it is read again.
        element = (await session.GetAsync<Country>(element.Id, Ct))!;
        element.Description = "Belarus";
        // The mark of the object is not what a write stores.
        element.DeletionMark = false;
        await session.UpdateAsync(element, Ct);

        var stored = await session.GetAsync<Country>(element.Id, Ct);
        Assert.Equal("Belarus", stored!.Description);
        Assert.True(stored.DeletionMark);
    }

    [Fact]
    public async Task An_update_of_an_element_without_an_id_or_a_version_and_of_one_that_is_not_stored_is_refused()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore();
        await using var session = await store.OpenSessionAsync(Ct);

        var absent = await Assert.ThrowsAsync<InvalidOperationException>(
            () => session.UpdateAsync(new Country { Id = Guid.NewGuid(), Description = "Nowhere", Version = 1 }, Ct));
        var unmarked = await Assert.ThrowsAsync<InvalidOperationException>(
            () => session.UpdateAsync(new Country { Description = "No id" }, Ct));
        var unread = await Assert.ThrowsAsync<InvalidOperationException>(
            () => session.UpdateAsync(new Country { Id = Guid.NewGuid(), Description = "Built by hand" }, Ct));

        Assert.Contains("is not stored in the catalog 'countries'", absent.Message);
        Assert.Contains("has no id", unmarked.Message);
        Assert.Contains("has no version", unread.Message);
    }

    [Fact]
    public async Task Only_a_group_can_be_the_parent_in_a_hierarchy_of_groups_and_elements()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore();
        await using var session = await store.OpenSessionAsync(Ct);
        var group = new Nomenclature { Code = Code(11), Description = "Lenses", IsGroup = true };
        await session.InsertAsync(group, Ct);
        var lens = new Nomenclature { Code = Code(11), Description = "Lens", Parent = group.Id };
        await session.InsertAsync(lens, Ct);

        var underElement = new Nomenclature { Code = Code(11), Parent = lens.Id };
        var notGroup = await Assert.ThrowsAsync<InvalidOperationException>(() => session.InsertAsync(underElement, Ct));
        var orphan = new Nomenclature { Code = Code(11), Parent = Guid.NewGuid() };
        var missing = await Assert.ThrowsAsync<InvalidOperationException>(() => session.InsertAsync(orphan, Ct));

        Assert.Contains($"The parent '{lens.Id}' of the element '{underElement.Id}' is not a group of the catalog 'nomenclature'", notGroup.Message);
        Assert.Contains("is not an element of the catalog 'nomenclature'", missing.Message);
        Assert.Null(await session.GetAsync<Nomenclature>(underElement.Id, Ct));
        Assert.Null(await session.GetAsync<Nomenclature>(orphan.Id, Ct));
        Assert.Equal(new[] { lens.Id }, (await session.SelectByParentAsync<Nomenclature>(group.Id, cancellationToken: Ct)).Select(element => element.Id).ToArray());
        Assert.Empty(await session.SelectByParentAsync<Nomenclature>(lens.Id, cancellationToken: Ct));
    }

    [Fact]
    public async Task A_group_cannot_move_under_its_own_descendant()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore();
        await using var session = await store.OpenSessionAsync(Ct);
        var top = new Nomenclature { Code = Code(11), IsGroup = true };
        await session.InsertAsync(top, Ct);
        var middle = new Nomenclature { Code = Code(11), IsGroup = true, Parent = top.Id };
        await session.InsertAsync(middle, Ct);
        var bottom = new Nomenclature { Code = Code(11), IsGroup = true, Parent = middle.Id };
        await session.InsertAsync(bottom, Ct);

        top.Parent = bottom.Id;
        var cycle = await Assert.ThrowsAsync<InvalidOperationException>(() => session.UpdateAsync(top, Ct));

        Assert.Contains($"'{bottom.Id}' of the element '{top.Id}' is the element itself or below it", cycle.Message);
        Assert.Null((await session.GetAsync<Nomenclature>(top.Id, Ct))!.Parent);

        // A group moves under another one that is not below it.
        bottom.Parent = top.Id;
        await session.UpdateAsync(bottom, Ct);
        Assert.Equal(new[] { middle.Id, bottom.Id }.OrderBy(id => id).ToArray(),
            (await session.SelectByParentAsync<Nomenclature>(top.Id, cancellationToken: Ct)).Select(element => element.Id).OrderBy(id => id).ToArray());
    }

    [Fact]
    public async Task The_kind_of_a_stored_element_cannot_change()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore();
        await using var session = await store.OpenSessionAsync(Ct);
        var element = new Nomenclature { Code = Code(11), Description = "Frame" };
        await session.InsertAsync(element, Ct);

        element.IsGroup = true;
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => session.UpdateAsync(element, Ct));

        Assert.Contains("and cannot become a group: the kind of a stored element cannot change", error.Message);
        Assert.False((await session.GetAsync<Nomenclature>(element.Id, Ct))!.IsGroup);
    }

    [Fact]
    public async Task A_group_with_children_is_not_deleted_and_an_empty_one_is()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore();
        await using var session = await store.OpenSessionAsync(Ct);
        var group = new Nomenclature { Code = Code(11), IsGroup = true };
        await session.InsertAsync(group, Ct);
        var child = new Nomenclature { Code = Code(11), Parent = group.Id };
        await session.InsertAsync(child, Ct);

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => session.DeleteAsync<Nomenclature>(group.Id, cancellationToken: Ct));

        Assert.Contains("has elements or groups under it and cannot be deleted", refused.Message);
        Assert.Contains($"The element '{group.Id}' of the catalog 'nomenclature'", refused.Message);
        Assert.NotNull(await session.GetAsync<Nomenclature>(group.Id, Ct));

        await session.DeleteAsync<Nomenclature>(child.Id, cancellationToken: Ct);
        await session.DeleteAsync<Nomenclature>(group.Id, cancellationToken: Ct);

        Assert.Null(await session.GetAsync<Nomenclature>(group.Id, Ct));
        var again = await Assert.ThrowsAsync<InvalidOperationException>(() => session.DeleteAsync<Nomenclature>(group.Id, cancellationToken: Ct));
        Assert.Contains("is not stored in the catalog 'nomenclature'", again.Message);
    }

    [Fact]
    public async Task The_hierarchy_under_a_parent_is_read_in_depth_first_order()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore();
        await using var session = await store.OpenSessionAsync(Ct);
        var prefix = Code(10);
        var top = new Nomenclature { Code = prefix + "9", IsGroup = true };
        await session.InsertAsync(top, Ct);
        var second = new Nomenclature { Code = prefix + "2", Parent = top.Id };
        // A group again, so that an element can stand under it.
        var first = new Nomenclature { Code = prefix + "1", IsGroup = true, Parent = top.Id };
        await session.InsertAsync(second, Ct);
        await session.InsertAsync(first, Ct);
        var underFirst = new Nomenclature { Code = prefix + "3", Parent = first.Id };
        await session.InsertAsync(underFirst, Ct);

        var children = await session.SelectByParentAsync<Nomenclature>(top.Id, cancellationToken: Ct);
        var hierarchy = await session.SelectInHierarchyAsync<Nomenclature>(top.Id, cancellationToken: Ct);

        Assert.Equal(new[] { first.Id, second.Id }, children.Select(element => element.Id).ToArray());
        // A parent comes before its children, and siblings follow the code.
        Assert.Equal(new[] { first.Id, underFirst.Id, second.Id }, hierarchy.Select(element => element.Id).ToArray());
    }

    [Fact]
    public async Task The_whole_hierarchy_is_read_from_the_root()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore();
        await using var session = await store.OpenSessionAsync(Ct);
        var prefix = Code(7);
        var root = new Job { Code = prefix + "1" };
        await session.InsertAsync(root, Ct);
        var child = new Job { Code = "CHILD-01", Parent = root.Id };
        await session.InsertAsync(child, Ct);

        var all = await session.SelectInHierarchyAsync<Job>(null, cancellationToken: Ct);

        Assert.Contains(all, job => job.Id == child.Id);
        Assert.Contains(all, job => job.Id == root.Id);
        Assert.Contains(prefix + "1", (await session.SelectByParentAsync<Job>(null, cancellationToken: Ct)).Select(job => job.Code));
    }

    [Fact]
    public async Task In_a_hierarchy_of_elements_an_element_can_be_a_parent_but_not_its_own_descendant()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore();
        await using var session = await store.OpenSessionAsync(Ct);
        var root = new Job { Code = Code(8) };
        await session.InsertAsync(root, Ct);
        var child = new Job { Code = "STEP-001", Parent = root.Id };
        await session.InsertAsync(child, Ct);
        var grandchild = new Job { Code = "STEP-002", Parent = child.Id, Due = new DateOnly(2026, 5, 1) };
        await session.InsertAsync(grandchild, Ct);

        root.Parent = grandchild.Id;
        var cycle = await Assert.ThrowsAsync<InvalidOperationException>(() => session.UpdateAsync(root, Ct));
        root.Parent = root.Id;
        var itself = await Assert.ThrowsAsync<InvalidOperationException>(() => session.UpdateAsync(root, Ct));

        Assert.Contains("cannot be its own ancestor", cycle.Message);
        Assert.Contains("cannot be its own parent", itself.Message);
        Assert.Equal(new DateOnly(2026, 5, 1), (await session.SelectByParentAsync<Job>(child.Id, cancellationToken: Ct))[0].Due);
    }

    [Fact]
    public async Task An_owned_catalog_needs_an_owner_that_exists_and_its_codes_are_unique_within_the_owner()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore();
        await using var session = await store.OpenSessionAsync(Ct);
        var lens = new Nomenclature { Code = Code(11) };
        var frame = new Nomenclature { Code = Code(11) };
        await session.InsertAsync(lens, Ct);
        await session.InsertAsync(frame, Ct);

        var noOwner = new Unit { Code = "1" };
        var none = await Assert.ThrowsAsync<InvalidOperationException>(() => session.InsertAsync(noOwner, Ct));
        var unknown = await Assert.ThrowsAsync<InvalidOperationException>(
            () => session.InsertAsync(new Unit { Code = "1", Owner = Guid.NewGuid() }, Ct));
        Assert.Contains($"the element '{noOwner.Id}' has none", none.Message);
        Assert.Contains("is not an element of the catalog 'nomenclature'", unknown.Message);

        var piece = new Unit { Code = "1", Description = "pcs", Owner = lens.Id, Factor = 1m };
        var box = new Unit { Code = "2", Description = "box", Owner = lens.Id, Factor = 10m };
        await session.InsertAsync(piece, Ct);
        await session.InsertAsync(box, Ct);
        // The same code under another owner is another code.
        await session.InsertAsync(new Unit { Code = "1", Description = "pcs", Owner = frame.Id }, Ct);
        var duplicate = await Assert.ThrowsAsync<InvalidOperationException>(
            () => session.InsertAsync(new Unit { Code = "1", Owner = lens.Id }, Ct));

        Assert.Contains("is not unique among the elements of the owner '" + lens.Id + "'", duplicate.Message);
        Assert.Equal("pcs", (await session.FindByCodeAsync<Unit>("1", lens.Id, cancellationToken: Ct))!.Description);
        Assert.Equal("box", (await session.FindByCodeAsync<Unit>("2", lens.Id, cancellationToken: Ct))!.Description);
        Assert.Equal(new[] { "1", "2" }, (await session.SelectByOwnerAsync<Unit>(lens.Id, cancellationToken: Ct)).Select(unit => unit.Code).ToArray());
        var noScope = await Assert.ThrowsAsync<InvalidOperationException>(() => session.FindByCodeAsync<Unit>("1", cancellationToken: Ct));
        Assert.Contains("unique within an owner", noScope.Message);
    }

    [Fact]
    public async Task A_code_is_unique_in_the_whole_catalog()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore();
        await using var session = await store.OpenSessionAsync(Ct);
        var lead = Guid.NewGuid();
        var first = new Partner { Code = Code(9), Description = "First", Lead = lead };
        await session.InsertAsync(first, Ct);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => session.InsertAsync(new Partner { Code = first.Code, Description = "Second" }, Ct));

        Assert.Contains($"The code '{first.Code}' of the element", error.Message);
        Assert.Contains($"is not unique in the catalog 'partners'", error.Message);
        var found = await session.FindByCodeAsync<Partner>(first.Code, cancellationToken: Ct);
        Assert.Equal(first.Id, found!.Id);
        Assert.Equal(lead, found.Lead);
    }

    [Fact]
    public async Task A_code_is_unique_within_the_parent_and_the_root_is_one_series()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore();
        await using var session = await store.OpenSessionAsync(Ct);
        var prefix = Code(4);
        var first = new Job { Code = prefix + "0001" };
        var second = new Job { Code = prefix + "0002" };
        await session.InsertAsync(first, Ct);
        await session.InsertAsync(second, Ct);
        var one = new Job { Code = "SAME-001", Parent = first.Id };
        var two = new Job { Code = "SAME-001", Parent = second.Id };
        await session.InsertAsync(one, Ct);
        await session.InsertAsync(two, Ct);

        var inRoot = await Assert.ThrowsAsync<InvalidOperationException>(
            () => session.InsertAsync(new Job { Code = first.Code }, Ct));

        Assert.Contains("is not unique among the elements of the root of the catalog 'jobs'", inRoot.Message);
        Assert.Equal(one.Id, (await session.FindByCodeAsync<Job>("SAME-001", parent: first.Id, cancellationToken: Ct))!.Id);
        Assert.Equal(two.Id, (await session.FindByCodeAsync<Job>("SAME-001", parent: second.Id, cancellationToken: Ct))!.Id);
        Assert.Null(await session.FindByCodeAsync<Job>("SAME-001", cancellationToken: Ct));
    }

    [Fact]
    public async Task An_element_that_cannot_be_written_is_refused_before_the_database_is_touched()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore();
        await using var session = await store.OpenSessionAsync(Ct);
        var longCode = new Nomenclature { Code = Code(11) + "1" };
        var noCode = new Nomenclature();
        var longDescription = new Country { Description = new string('x', 151) };

        var code = await Assert.ThrowsAsync<InvalidOperationException>(() => session.InsertAsync(longCode, Ct));
        var empty = await Assert.ThrowsAsync<InvalidOperationException>(() => session.InsertAsync(noCode, Ct));
        var description = await Assert.ThrowsAsync<InvalidOperationException>(() => session.InsertAsync(longDescription, Ct));

        Assert.Contains("has 12 characters; the code of the catalog 'nomenclature' has at most 11", code.Message);
        Assert.Contains("the code of the element '" + noCode.Id + "' is empty", empty.Message);
        Assert.Contains("has 151 characters; the description of the catalog 'countries' has at most 150", description.Message);
        Assert.Null(await session.GetAsync<Nomenclature>(longCode.Id, Ct));
        Assert.Null(await session.GetAsync<Nomenclature>(noCode.Id, Ct));
        Assert.Null(await session.GetAsync<Country>(longDescription.Id, Ct));
    }

    [Fact]
    public async Task A_standard_attribute_the_catalog_does_not_store_is_left_out_of_the_write()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore();
        await using var session = await store.OpenSessionAsync(Ct);
        var element = new Country { Description = "Belarus", Code = "BY", Parent = Guid.NewGuid(), IsGroup = true, Owner = Guid.NewGuid() };

        await session.InsertAsync(element, Ct);
        var stored = await session.GetAsync<Country>(element.Id, Ct);

        Assert.Null(element.Code);
        Assert.Null(element.Parent);
        Assert.Null(element.Owner);
        Assert.False(element.IsGroup);
        Assert.Equal("Belarus", stored!.Description);
        Assert.Null(stored.Code);
        Assert.False(stored.IsGroup);
    }

    [Fact]
    public async Task A_marked_group_marks_what_is_under_it_and_unmarking_clears_it()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore();
        await using var session = await store.OpenSessionAsync(Ct);
        var top = new Nomenclature { Code = Code(11), IsGroup = true };
        await session.InsertAsync(top, Ct);
        var element = new Nomenclature { Code = Code(11), Parent = top.Id };
        var sub = new Nomenclature { Code = Code(11), IsGroup = true, Parent = top.Id };
        var other = new Nomenclature { Code = Code(11) };
        await session.InsertAsync(element, Ct);
        await session.InsertAsync(sub, Ct);
        await session.InsertAsync(other, Ct);
        var underSub = new Nomenclature { Code = Code(11), Parent = sub.Id };
        await session.InsertAsync(underSub, Ct);

        await session.SetDeletionMarkAsync<Nomenclature>(top.Id, cancellationToken: Ct);

        var family = new[] { top.Id, element.Id, sub.Id, underSub.Id };
        foreach (var id in family)
        {
            Assert.True((await session.GetAsync<Nomenclature>(id, Ct))!.DeletionMark);
        }

        Assert.False((await session.GetAsync<Nomenclature>(other.Id, Ct))!.DeletionMark);

        await session.SetDeletionMarkAsync<Nomenclature>(top.Id, mark: false, cancellationToken: Ct);

        foreach (var id in family)
        {
            Assert.False((await session.GetAsync<Nomenclature>(id, Ct))!.DeletionMark);
        }
    }

    [Fact]
    public async Task A_marked_owner_marks_the_elements_of_its_owned_catalogs_two_levels_down()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore();
        await using var session = await store.OpenSessionAsync(Ct);
        var lens = new Nomenclature { Code = Code(11) };
        await session.InsertAsync(lens, Ct);
        var unit = new Unit { Code = "1", Owner = lens.Id };
        await session.InsertAsync(unit, Ct);
        var package = new Package { Owner = unit.Id, Pieces = 12 };
        await session.InsertAsync(package, Ct);

        await session.SetDeletionMarkAsync<Nomenclature>(lens.Id, cancellationToken: Ct);

        Assert.True((await session.GetAsync<Unit>(unit.Id, Ct))!.DeletionMark);
        Assert.True((await session.GetAsync<Package>(package.Id, Ct))!.DeletionMark);

        await session.SetDeletionMarkAsync<Nomenclature>(lens.Id, mark: false, cancellationToken: Ct);

        Assert.False((await session.GetAsync<Unit>(unit.Id, Ct))!.DeletionMark);
        Assert.False((await session.GetAsync<Package>(package.Id, Ct))!.DeletionMark);
    }

    [Fact]
    public async Task A_marked_element_that_is_not_stored_is_refused()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore();
        await using var session = await store.OpenSessionAsync(Ct);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => session.SetDeletionMarkAsync<Country>(Guid.NewGuid(), cancellationToken: Ct));

        Assert.Contains("is not stored in the catalog 'countries'", error.Message);
    }

    [Fact]
    public async Task A_deleted_owner_takes_the_elements_of_its_owned_catalogs_with_it()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore();
        await using var session = await store.OpenSessionAsync(Ct);
        var lens = new Nomenclature { Code = Code(11) };
        var frame = new Nomenclature { Code = Code(11) };
        await session.InsertAsync(lens, Ct);
        await session.InsertAsync(frame, Ct);
        var unit = new Unit { Code = "1", Owner = lens.Id };
        await session.InsertAsync(unit, Ct);
        var package = new Package { Owner = unit.Id };
        await session.InsertAsync(package, Ct);
        var other = new Unit { Code = "1", Owner = frame.Id };
        await session.InsertAsync(other, Ct);

        await session.DeleteAsync<Nomenclature>(lens.Id, cancellationToken: Ct);

        Assert.Null(await session.GetAsync<Nomenclature>(lens.Id, Ct));
        Assert.Null(await session.GetAsync<Unit>(unit.Id, Ct));
        Assert.Null(await session.GetAsync<Package>(package.Id, Ct));
        Assert.NotNull(await session.GetAsync<Unit>(other.Id, Ct));
    }

    [Fact]
    public async Task Readers_answer_marked_elements_too_and_a_condition_selects_them()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore();
        await using var session = await store.OpenSessionAsync(Ct);
        var marked = new Partner { Code = Code(9), Description = "Marked " + Code(8) };
        var plain = new Partner { Code = Code(9), Description = "Plain " + Code(8) };
        await session.InsertAsync(marked, Ct);
        await session.InsertAsync(plain, Ct);
        await session.SetDeletionMarkAsync<Partner>(marked.Id, cancellationToken: Ct);
        var ids = new[] { marked.Id, plain.Id };

        var all = await session.SelectAsync<Partner>(x => ids.Contains(x.Id), cancellationToken: Ct);
        var unmarked = await session.SelectAsync<Partner>(x => ids.Contains(x.Id) && !x.DeletionMark, cancellationToken: Ct);

        Assert.Equal(new[] { marked.Id, plain.Id }.OrderBy(id => id).ToArray(), all.Select(partner => partner.Id).OrderBy(id => id).ToArray());
        Assert.Equal(new[] { plain.Id }, unmarked.Select(partner => partner.Id).ToArray());
        Assert.Equal(marked.Id, (await session.FindByDescriptionAsync<Partner>(marked.Description!, Ct))!.Id);
    }

    [Fact]
    public async Task The_mark_of_a_group_reaches_the_owned_elements_of_everything_under_it()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore();
        await using var session = await store.OpenSessionAsync(Ct);
        var group = new Nomenclature { Code = Code(11), IsGroup = true };
        await session.InsertAsync(group, Ct);
        var lens = new Nomenclature { Code = Code(11), Parent = group.Id };
        await session.InsertAsync(lens, Ct);
        var unit = new Unit { Code = "1", Owner = lens.Id };
        await session.InsertAsync(unit, Ct);
        var package = new Package { Owner = unit.Id };
        await session.InsertAsync(package, Ct);
        var outside = new Nomenclature { Code = Code(11) };
        await session.InsertAsync(outside, Ct);
        var otherUnit = new Unit { Code = "1", Owner = outside.Id };
        await session.InsertAsync(otherUnit, Ct);

        await session.SetDeletionMarkAsync<Nomenclature>(group.Id, cancellationToken: Ct);

        Assert.True((await session.GetAsync<Unit>(unit.Id, Ct))!.DeletionMark);
        Assert.True((await session.GetAsync<Package>(package.Id, Ct))!.DeletionMark);
        Assert.False((await session.GetAsync<Unit>(otherUnit.Id, Ct))!.DeletionMark);

        await session.SetDeletionMarkAsync<Nomenclature>(group.Id, mark: false, cancellationToken: Ct);

        Assert.False((await session.GetAsync<Unit>(unit.Id, Ct))!.DeletionMark);
        Assert.False((await session.GetAsync<Package>(package.Id, Ct))!.DeletionMark);
    }

    [Fact]
    public async Task The_rows_are_ordered_by_the_code_or_else_by_the_description()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore();
        await using var session = await store.OpenSessionAsync(Ct);
        var prefix = Code(8);
        var countries = new[] { new Country { Description = "Zeta" }, new Country { Description = "Alpha" }, new Country { Description = "Beta" } };
        var partners = new[]
        {
            new Partner { Code = prefix + "3" }, new Partner { Code = prefix + "1" }, new Partner { Code = prefix + "2" },
        };
        foreach (var country in countries)
        {
            await session.InsertAsync(country, Ct);
        }

        foreach (var partner in partners)
        {
            await session.InsertAsync(partner, Ct);
        }

        var countryIds = countries.Select(country => country.Id).ToArray();
        var partnerIds = partners.Select(partner => partner.Id).ToArray();

        Assert.Equal(new[] { "Alpha", "Beta", "Zeta" }, (await session.SelectAsync<Country>(x => countryIds.Contains(x.Id), cancellationToken: Ct)).Select(country => country.Description).ToArray());
        Assert.Equal(new[] { "1", "2", "3" }, (await session.SelectAsync<Partner>(x => partnerIds.Contains(x.Id), cancellationToken: Ct)).Select(partner => partner.Code!.Substring(8)).ToArray());
    }

    [Fact]
    public async Task A_cycle_made_without_the_library_does_not_hang_the_hierarchy()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore();
        await using var session = await store.OpenSessionAsync(Ct);
        var first = new Job { Code = Code(8) };
        var second = new Job { Code = Code(8) };
        await session.InsertAsync(first, Ct);
        await session.InsertAsync(second, Ct);

        // The connection is the application's: a cycle gets in under the library, which refuses it in its own writes.
        await using (var command = new NpgsqlCommand(
            """
            UPDATE "cat"."jobs" SET "parent" = @second WHERE "id" = @first;
            UPDATE "cat"."jobs" SET "parent" = @first WHERE "id" = @second;
            """, session.Connection))
        {
            command.Parameters.AddWithValue("first", first.Id);
            command.Parameters.AddWithValue("second", second.Id);
            await command.ExecuteNonQueryAsync(Ct);
        }

        var under = await session.SelectInHierarchyAsync<Job>(first.Id, cancellationToken: Ct);

        // The loop is cut where the first element would come back: each element appears once.
        Assert.Equal(new[] { second.Id, first.Id }, under.Select(job => job.Id).ToArray());
    }

    [Fact]
    public async Task A_write_runs_in_the_transaction_of_the_session()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore();
        await using var session = await store.OpenSessionAsync(Ct);
        var element = new Country { Description = "Rolled back" };

        await session.BeginTransactionAsync(cancellationToken: Ct);
        await session.InsertAsync(element, Ct);
        await session.RollbackAsync(Ct);

        Assert.Null(await session.GetAsync<Country>(element.Id, Ct));
    }

    [Fact]
    public async Task A_contract_needs_its_partner_as_the_owner_and_a_group_as_its_parent()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore();
        await using var session = await store.OpenSessionAsync(Ct);
        var partner = new Partner { Code = Code(9) };
        var other = new Partner { Code = Code(9) };
        await session.InsertAsync(partner, Ct);
        await session.InsertAsync(other, Ct);
        var folder = new Contract { Code = "F-00001", IsGroup = true, Owner = partner.Id };
        await session.InsertAsync(folder, Ct);
        var supply = new Contract { Code = "C-00001", Owner = partner.Id, Parent = folder.Id, Signed = new DateOnly(2026, 2, 1) };
        await session.InsertAsync(supply, Ct);

        var noOwner = new Contract { Code = "C-00001" };
        var unknownOwner = new Contract { Code = "C-00001", Owner = Guid.NewGuid() };
        var underElement = new Contract { Code = "C-00002", Owner = partner.Id, Parent = supply.Id };
        var none = await Assert.ThrowsAsync<InvalidOperationException>(() => session.InsertAsync(noOwner, Ct));
        var unknown = await Assert.ThrowsAsync<InvalidOperationException>(() => session.InsertAsync(unknownOwner, Ct));
        var notGroup = await Assert.ThrowsAsync<InvalidOperationException>(() => session.InsertAsync(underElement, Ct));

        await session.InsertAsync(new Contract { Code = "C-00002", Owner = partner.Id }, Ct);
        var duplicate = await Assert.ThrowsAsync<InvalidOperationException>(
            () => session.InsertAsync(new Contract { Code = "C-00001", Owner = partner.Id }, Ct));
        // The same code under another owner is another code.
        await session.InsertAsync(new Contract { Code = "C-00001", Owner = other.Id }, Ct);

        Assert.Contains($"the element '{noOwner.Id}' has none", none.Message);
        Assert.Contains("is not an element of the catalog 'partners'", unknown.Message);
        Assert.Contains($"The parent '{supply.Id}' of the element '{underElement.Id}' is not a group of the catalog 'contracts'", notGroup.Message);
        Assert.Contains($"is not unique among the elements of the owner '{partner.Id}'", duplicate.Message);
        Assert.Equal(supply.Id, (await session.FindByCodeAsync<Contract>("C-00001", partner.Id, cancellationToken: Ct))!.Id);
        Assert.Equal(new DateOnly(2026, 2, 1), (await session.GetAsync<Contract>(supply.Id, Ct))!.Signed);
        Assert.Equal(new[] { "C-00001", "C-00002", "F-00001" }, (await session.SelectByOwnerAsync<Contract>(partner.Id, cancellationToken: Ct)).Select(contract => contract.Code).ToArray());
        Assert.Equal(new[] { supply.Id }, (await session.SelectInHierarchyAsync<Contract>(folder.Id, cancellationToken: Ct)).Select(contract => contract.Id).ToArray());
    }

    [Fact]
    public async Task A_marked_or_deleted_partner_takes_its_contracts_with_it_in_their_groups()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore();
        await using var session = await store.OpenSessionAsync(Ct);
        var partner = new Partner { Code = Code(9) };
        var other = new Partner { Code = Code(9) };
        await session.InsertAsync(partner, Ct);
        await session.InsertAsync(other, Ct);
        var folder = new Contract { Code = "F-00001", IsGroup = true, Owner = partner.Id };
        await session.InsertAsync(folder, Ct);
        var supply = new Contract { Code = "C-00001", Owner = partner.Id, Parent = folder.Id };
        await session.InsertAsync(supply, Ct);
        var retail = new Contract { Code = "C-00002", Owner = partner.Id };
        await session.InsertAsync(retail, Ct);
        var foreign = new Contract { Code = "C-00001", Owner = other.Id };
        await session.InsertAsync(foreign, Ct);
        var contracts = new[] { folder.Id, supply.Id, retail.Id };

        await session.SetDeletionMarkAsync<Partner>(partner.Id, cancellationToken: Ct);

        foreach (var id in contracts)
        {
            Assert.True((await session.GetAsync<Contract>(id, Ct))!.DeletionMark);
        }

        Assert.False((await session.GetAsync<Contract>(foreign.Id, Ct))!.DeletionMark);

        await session.SetDeletionMarkAsync<Partner>(partner.Id, mark: false, cancellationToken: Ct);

        foreach (var id in contracts)
        {
            Assert.False((await session.GetAsync<Contract>(id, Ct))!.DeletionMark);
        }

        await session.DeleteAsync<Partner>(partner.Id, cancellationToken: Ct);

        foreach (var id in contracts)
        {
            Assert.Null(await session.GetAsync<Contract>(id, Ct));
        }

        Assert.NotNull(await session.GetAsync<Contract>(foreign.Id, Ct));
    }

    [Fact]
    public async Task An_enumeration_requisite_is_written_read_and_compared_as_its_value()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore();
        await using var session = await store.OpenSessionAsync(Ct);
        var work = new Offer { Code = Code(9), Description = "Repair", Kind = OfferKind.Work, Delivery = DeliveryWay.Courier };
        var service = new Offer { Code = Code(9), Description = "Advice", Kind = OfferKind.Service };
        await session.InsertAsync(work, Ct);
        await session.InsertAsync(service, Ct);

        var stored = (await session.GetAsync<Offer>(work.Id, Ct))!;
        Assert.Equal(OfferKind.Work, stored.Kind);
        Assert.Equal(DeliveryWay.Courier, stored.Delivery);
        Assert.Null((await session.GetAsync<Offer>(service.Id, Ct))!.Delivery);

        work.Kind = OfferKind.Goods;
        work.Delivery = null;
        await session.UpdateAsync(work, Ct);

        Assert.Equal(OfferKind.Goods, (await session.GetAsync<Offer>(work.Id, Ct))!.Kind);
        var mine = new[] { work.Id, service.Id };
        Assert.Equal(new[] { work.Id }, (await session.SelectAsync<Offer>(x => mine.Contains(x.Id) && x.Kind == OfferKind.Goods, cancellationToken: Ct)).Select(element => element.Id).ToArray());
    }

    [Fact]
    public async Task An_insert_sets_the_version_on_the_element_and_every_reader_answers_it()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore();
        await using var session = await store.OpenSessionAsync(Ct);
        var description = "Versioned " + Code(8);
        var element = new Partner { Code = Code(9), Description = description };
        await session.InsertAsync(element, Ct);

        Assert.NotEqual(0L, element.Version);

        var byId = (await session.GetAsync<Partner>(element.Id, Ct))!;
        var byCode = (await session.FindByCodeAsync<Partner>(element.Code!, cancellationToken: Ct))!;
        var byDescription = (await session.FindByDescriptionAsync<Partner>(description, Ct))!;
        var selected = (await session.SelectAsync<Partner>(x => x.Id == element.Id, cancellationToken: Ct))[0];

        Assert.All([byId, byCode, byDescription, selected], read => Assert.Equal(element.Version, read.Version));
    }

    [Fact]
    public async Task An_update_refuses_an_element_changed_since_it_was_read_and_learns_the_new_version_of_the_row()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore();
        await using var session = await store.OpenSessionAsync(Ct);
        var first = new Country { Description = "First " + Code(8) };
        await session.InsertAsync(first, Ct);
        var one = (await session.GetAsync<Country>(first.Id, Ct))!;
        var two = (await session.GetAsync<Country>(first.Id, Ct))!;

        one.Description = "Changed by one";
        await session.UpdateAsync(one, Ct);
        Assert.NotEqual(two.Version, one.Version);

        // The object two is as the row was before the write of one: its version is not the version of the row any more.
        two.Description = "Changed by two";
        var stale = await Assert.ThrowsAsync<InvalidOperationException>(() => session.UpdateAsync(two, Ct));

        Assert.Contains($"The element '{two.Id}' of the catalog 'countries' was changed by another session since it was read", stale.Message);
        Assert.Equal("Changed by one", (await session.GetAsync<Country>(first.Id, Ct))!.Description);

        // The object that was written carries the version of its row: it is written again without being read.
        one.Description = "Changed by one again";
        await session.UpdateAsync(one, Ct);

        var stored = (await session.GetAsync<Country>(first.Id, Ct))!;
        Assert.Equal("Changed by one again", stored.Description);
        Assert.Equal(one.Version, stored.Version);
    }

    [Fact]
    public async Task A_delete_and_a_mark_refuse_a_version_the_element_no_longer_has()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore();
        await using var session = await store.OpenSessionAsync(Ct);
        var element = new Country { Description = "Guarded " + Code(8) };
        await session.InsertAsync(element, Ct);
        var stale = element.Version;
        var read = (await session.GetAsync<Country>(element.Id, Ct))!;
        read.Description = "Guarded twice";
        await session.UpdateAsync(read, Ct);

        var deleted = await Assert.ThrowsAsync<InvalidOperationException>(() => session.DeleteAsync<Country>(element.Id, stale, Ct));
        var marked = await Assert.ThrowsAsync<InvalidOperationException>(
            () => session.SetDeletionMarkAsync<Country>(element.Id, version: stale, cancellationToken: Ct));

        Assert.Contains("was changed by another session since it was read", deleted.Message);
        Assert.Contains("was changed by another session since it was read", marked.Message);
        var stored = (await session.GetAsync<Country>(element.Id, Ct))!;
        Assert.Equal("Guarded twice", stored.Description);
        Assert.False(stored.DeletionMark);

        // The version of the last write passes. The mark writes the row, so the element is read again before it goes.
        await session.SetDeletionMarkAsync<Country>(element.Id, version: read.Version, cancellationToken: Ct);
        Assert.True((await session.GetAsync<Country>(element.Id, Ct))!.DeletionMark);

        await session.DeleteAsync<Country>(element.Id, (await session.GetAsync<Country>(element.Id, Ct))!.Version, Ct);

        Assert.Null(await session.GetAsync<Country>(element.Id, Ct));
    }

    [Fact]
    public async Task A_parent_of_another_owner_stands_above_no_element()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore();
        await using var session = await store.OpenSessionAsync(Ct);
        var partner = new Partner { Code = Code(9) };
        var other = new Partner { Code = Code(9) };
        await session.InsertAsync(partner, Ct);
        await session.InsertAsync(other, Ct);
        var folder = new Contract { Code = Code(7), IsGroup = true, Owner = partner.Id };
        await session.InsertAsync(folder, Ct);

        var underForeign = new Contract { Code = Code(7), Owner = other.Id, Parent = folder.Id };
        var insert = await Assert.ThrowsAsync<InvalidOperationException>(() => session.InsertAsync(underForeign, Ct));

        Assert.Contains($"The parent '{folder.Id}' of the element '{underForeign.Id}' has another owner in the catalog 'contracts'", insert.Message);
        Assert.Null(await session.GetAsync<Contract>(underForeign.Id, Ct));

        // An element of another owner moves under the folder as little as it is inserted there.
        var own = new Contract { Code = Code(7), Owner = other.Id };
        await session.InsertAsync(own, Ct);
        own = (await session.GetAsync<Contract>(own.Id, Ct))!;
        own.Parent = folder.Id;
        var move = await Assert.ThrowsAsync<InvalidOperationException>(() => session.UpdateAsync(own, Ct));

        Assert.Contains($"The parent '{folder.Id}' of the element '{own.Id}' has another owner in the catalog 'contracts'", move.Message);
        Assert.Null((await session.GetAsync<Contract>(own.Id, Ct))!.Parent);

        // Under a folder of its own owner the element stands.
        var ownFolder = new Contract { Code = Code(7), IsGroup = true, Owner = other.Id };
        await session.InsertAsync(ownFolder, Ct);
        own = (await session.GetAsync<Contract>(own.Id, Ct))!;
        own.Parent = ownFolder.Id;
        await session.UpdateAsync(own, Ct);

        Assert.Equal(ownFolder.Id, (await session.GetAsync<Contract>(own.Id, Ct))!.Parent);
    }

    [Fact]
    public async Task The_owner_of_an_element_with_elements_of_another_owner_under_it_does_not_change()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore();
        await using var session = await store.OpenSessionAsync(Ct);
        var partner = new Partner { Code = Code(9) };
        var other = new Partner { Code = Code(9) };
        await session.InsertAsync(partner, Ct);
        await session.InsertAsync(other, Ct);
        var folder = new Contract { Code = Code(7), IsGroup = true, Owner = partner.Id };
        await session.InsertAsync(folder, Ct);
        var supply = new Contract { Code = Code(7), Owner = partner.Id, Parent = folder.Id };
        await session.InsertAsync(supply, Ct);

        // An object that has just been written carries the version of its row, so it is written again without being read.
        var stored = (await session.GetAsync<Contract>(folder.Id, Ct))!;
        stored.Owner = other.Id;
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => session.UpdateAsync(stored, Ct));

        Assert.Contains(
            $"The owner of the element '{folder.Id}' of the catalog 'contracts' cannot change: elements or groups under it have another owner",
            refused.Message);
        Assert.Equal(partner.Id, (await session.GetAsync<Contract>(folder.Id, Ct))!.Owner);

        // What is under the folder goes out of it first: at the root the contract takes another owner, then the empty folder does.
        supply.Parent = null;
        await session.UpdateAsync(supply, Ct);
        supply.Owner = other.Id;
        await session.UpdateAsync(supply, Ct);
        stored = (await session.GetAsync<Contract>(folder.Id, Ct))!;
        stored.Owner = other.Id;
        await session.UpdateAsync(stored, Ct);

        Assert.Equal(other.Id, (await session.GetAsync<Contract>(folder.Id, Ct))!.Owner);

        // The contract stands under the folder again: both are of one owner now.
        supply.Parent = folder.Id;
        await session.UpdateAsync(supply, Ct);

        Assert.Equal(folder.Id, (await session.GetAsync<Contract>(supply.Id, Ct))!.Parent);
    }

    [Fact]
    public async Task A_group_may_have_no_code_and_comes_before_the_coded_elements_of_its_parent()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore();
        await using var session = await store.OpenSessionAsync(Ct);
        var prefix = Code(6);
        var top = new Nomenclature { Description = "Top " + prefix, IsGroup = true };
        await session.InsertAsync(top, Ct);
        var element = new Nomenclature { Code = prefix + "9", Parent = top.Id };
        var second = new Nomenclature { Description = "B group", IsGroup = true, Parent = top.Id };
        var first = new Nomenclature { Description = "A group", IsGroup = true, Parent = top.Id };
        await session.InsertAsync(element, Ct);
        await session.InsertAsync(second, Ct);
        await session.InsertAsync(first, Ct);

        // The code of a group is left out, and two groups without one are no clash of codes.
        Assert.Null(top.Code);
        Assert.Null((await session.GetAsync<Nomenclature>(top.Id, Ct))!.Code);
        Assert.Equal(
            new[] { first.Id, second.Id, element.Id },
            (await session.SelectByParentAsync<Nomenclature>(top.Id, cancellationToken: Ct)).Select(element => element.Id).ToArray());
        Assert.Equal(
            new[] { first.Id, second.Id, element.Id },
            (await session.SelectInHierarchyAsync<Nomenclature>(top.Id, cancellationToken: Ct)).Select(element => element.Id).ToArray());
        Assert.Equal(element.Id, (await session.FindByCodeAsync<Nomenclature>(prefix + "9", cancellationToken: Ct))!.Id);
    }

    [Fact]
    public async Task The_readers_of_a_parent_an_owner_and_a_hierarchy_take_a_condition()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore();
        await using var session = await store.OpenSessionAsync(Ct);
        var top = new Nomenclature { Description = "Tree " + Code(8), IsGroup = true };
        await session.InsertAsync(top, Ct);
        var sub = new Nomenclature { Description = "Branch", IsGroup = true, Parent = top.Id };
        var plain = new Nomenclature { Code = Code(11), Parent = top.Id };
        await session.InsertAsync(sub, Ct);
        var underSub = new Nomenclature { Code = Code(11), Parent = sub.Id };
        await session.InsertAsync(plain, Ct);
        await session.InsertAsync(underSub, Ct);
        await session.SetDeletionMarkAsync<Nomenclature>(sub.Id, cancellationToken: Ct);

        // The mark reached what is under the group, and the element under it had its mark cleared on its own.
        Assert.True((await session.GetAsync<Nomenclature>(underSub.Id, Ct))!.DeletionMark);
        await session.SetDeletionMarkAsync<Nomenclature>(underSub.Id, mark: false, cancellationToken: Ct);

        // The traversal goes through the marked group: what is under it is answered when it matches the condition.
        // The group comes before the coded element, as a row without a code does, and what is under it comes with it.
        Assert.Equal(
            new[] { underSub.Id, plain.Id },
            (await session.SelectInHierarchyAsync<Nomenclature>(top.Id, x => !x.DeletionMark, cancellationToken: Ct)).Select(element => element.Id).ToArray());
        Assert.Equal(
            new[] { sub.Id },
            (await session.SelectByParentAsync<Nomenclature>(top.Id, x => x.IsGroup, cancellationToken: Ct)).Select(element => element.Id).ToArray());

        var partner = new Partner { Code = Code(9) };
        await session.InsertAsync(partner, Ct);
        var folder = new Contract { Code = Code(7), IsGroup = true, Owner = partner.Id };
        var supply = new Contract { Code = Code(7), Owner = partner.Id };
        await session.InsertAsync(folder, Ct);
        await session.InsertAsync(supply, Ct);

        Assert.Equal(
            new[] { supply.Id },
            (await session.SelectByOwnerAsync<Contract>(partner.Id, x => !x.IsGroup, cancellationToken: Ct)).Select(contract => contract.Id).ToArray());
    }

    [Fact]
    public async Task A_code_not_unique_inside_the_transaction_of_the_session_says_that_the_transaction_is_aborted()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore();
        await using var session = await store.OpenSessionAsync(Ct);
        var first = new Partner { Code = Code(9) };
        await session.InsertAsync(first, Ct);
        await session.BeginTransactionAsync(cancellationToken: Ct);
        var second = new Partner { Code = first.Code };

        var inside = await Assert.ThrowsAsync<InvalidOperationException>(() => session.InsertAsync(second, Ct));

        Assert.Contains("is not unique in the catalog 'partners'", inside.Message);
        Assert.Contains("The transaction is aborted: roll it back.", inside.Message);
        await session.RollbackAsync(Ct);
        Assert.Null(await session.GetAsync<Partner>(second.Id, Ct));

        // Without a transaction of the session the library rolled back its own, and there is nothing left to do.
        var outside = await Assert.ThrowsAsync<InvalidOperationException>(
            () => session.InsertAsync(new Partner { Code = first.Code }, Ct));

        Assert.Contains("is not unique in the catalog 'partners'", outside.Message);
        Assert.DoesNotContain("aborted", outside.Message);
    }

    [Fact]
    public async Task A_page_answers_at_most_its_limit_rows_from_its_offset_in_the_order_of_the_catalog()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore();
        await using var session = await store.OpenSessionAsync(Ct);
        var prefix = Code(8);
        var partners = Enumerable.Range(1, 5).Select(number => new Partner { Code = prefix + number }).ToArray();
        foreach (var partner in partners)
        {
            await session.InsertAsync(partner, Ct);
        }

        // The offset counts the rows the condition answers: the page is cut from them, in the order of the catalog.
        var ids = partners.Select(partner => partner.Id).ToArray();
        Expression<Func<Partner, bool>> mine = x => ids.Contains(x.Id);

        Assert.Equal(
            new[] { prefix + "1", prefix + "2" },
            (await session.SelectAsync(mine, offset: 0, limit: 2, cancellationToken: Ct)).Select(partner => partner.Code).ToArray());
        Assert.Equal(
            new[] { prefix + "3", prefix + "4" },
            (await session.SelectAsync(mine, offset: 2, limit: 2, cancellationToken: Ct)).Select(partner => partner.Code).ToArray());
        Assert.Equal(
            new[] { prefix + "5" },
            (await session.SelectAsync(mine, offset: 4, limit: 2, cancellationToken: Ct)).Select(partner => partner.Code).ToArray());

        // Past the last row a page is empty, and so is one that asks for no rows.
        Assert.Empty(await session.SelectAsync(mine, offset: 5, limit: 2, cancellationToken: Ct));
        Assert.Empty(await session.SelectAsync(mine, limit: 0, cancellationToken: Ct));

        // Without a limit the rows go on to the end; without a condition the offset is a place among every row of the catalog.
        Assert.Equal(
            new[] { prefix + "4", prefix + "5" },
            (await session.SelectAsync(mine, offset: 3, cancellationToken: Ct)).Select(partner => partner.Code).ToArray());
        var second = (await session.SelectAsync<Partner>(offset: 1, limit: 2, cancellationToken: Ct))[0];

        Assert.Equal((await session.SelectAsync<Partner>(limit: 2, cancellationToken: Ct))[1].Id, second.Id);

        // A catalog without a code is ordered by its description, and its pages are cut the same way.
        var countries = new[]
        {
            new Country { Description = prefix + " Zeta" }, new Country { Description = prefix + " Alpha" }, new Country { Description = prefix + " Beta" },
        };
        foreach (var country in countries)
        {
            await session.InsertAsync(country, Ct);
        }

        var countryIds = countries.Select(country => country.Id).ToArray();

        Assert.Equal(
            new[] { prefix + " Beta" },
            (await session.SelectAsync<Country>(x => countryIds.Contains(x.Id), offset: 1, limit: 1, cancellationToken: Ct)).Select(country => country.Description).ToArray());
    }

    [Fact]
    public async Task The_children_of_a_parent_and_the_elements_of_an_owner_are_paged()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore();
        await using var session = await store.OpenSessionAsync(Ct);
        var prefix = Code(6);
        var top = new Nomenclature { Description = "Paged " + prefix, IsGroup = true };
        await session.InsertAsync(top, Ct);
        var groups = new[]
        {
            new Nomenclature { Description = "C", IsGroup = true, Parent = top.Id },
            new Nomenclature { Description = "A", IsGroup = true, Parent = top.Id },
            new Nomenclature { Description = "B", IsGroup = true, Parent = top.Id },
        };
        var elements = new[]
        {
            new Nomenclature { Code = prefix + "3", Parent = top.Id },
            new Nomenclature { Code = prefix + "1", Parent = top.Id },
            new Nomenclature { Code = prefix + "2", Parent = top.Id },
        };
        foreach (var child in groups.Concat(elements))
        {
            await session.InsertAsync(child, Ct);
        }

        // The groups come first, without a code, by their description; then the elements by theirs.
        Assert.Equal(
            new[] { groups[1].Id, groups[2].Id },
            (await session.SelectByParentAsync<Nomenclature>(top.Id, offset: 0, limit: 2, cancellationToken: Ct)).Select(element => element.Id).ToArray());
        Assert.Equal(
            new[] { groups[0].Id, elements[1].Id },
            (await session.SelectByParentAsync<Nomenclature>(top.Id, offset: 2, limit: 2, cancellationToken: Ct)).Select(element => element.Id).ToArray());
        Assert.Equal(
            new[] { elements[2].Id, elements[0].Id },
            (await session.SelectByParentAsync<Nomenclature>(top.Id, offset: 4, cancellationToken: Ct)).Select(element => element.Id).ToArray());

        // The condition comes first: the page is cut from the groups alone.
        Assert.Equal(
            new[] { groups[2].Id, groups[0].Id },
            (await session.SelectByParentAsync<Nomenclature>(top.Id, x => x.IsGroup, offset: 1, limit: 2, cancellationToken: Ct)).Select(element => element.Id).ToArray());

        var units = new[]
        {
            new Unit { Code = "1", Owner = elements[1].Id },
            new Unit { Code = "2", Owner = elements[1].Id },
            new Unit { Code = "3", Owner = elements[1].Id },
        };
        foreach (var unit in units)
        {
            await session.InsertAsync(unit, Ct);
        }

        // The elements of an owner are paged the same way.
        Assert.Equal(
            new[] { units[1].Id, units[2].Id },
            (await session.SelectByOwnerAsync<Unit>(elements[1].Id, offset: 1, limit: 2, cancellationToken: Ct)).Select(unit => unit.Id).ToArray());
        Assert.Equal(
            new[] { units[2].Id },
            (await session.SelectByOwnerAsync<Unit>(elements[1].Id, x => x.Code != "1", offset: 1, limit: 1, cancellationToken: Ct)).Select(unit => unit.Id).ToArray());
    }

    [Fact]
    public async Task The_hierarchy_is_paged_by_the_path_of_the_tree()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore();
        await using var session = await store.OpenSessionAsync(Ct);
        var prefix = Code(6);
        var top = new Nomenclature { Description = "Paged tree " + prefix, IsGroup = true };
        await session.InsertAsync(top, Ct);
        var branchA = new Nomenclature { Description = "A", IsGroup = true, Parent = top.Id };
        var branchB = new Nomenclature { Description = "B", IsGroup = true, Parent = top.Id };
        await session.InsertAsync(branchA, Ct);
        await session.InsertAsync(branchB, Ct);
        var underA = new Nomenclature { Code = prefix + "11", Parent = branchA.Id };
        var underB = new Nomenclature { Code = prefix + "21", Parent = branchB.Id };
        await session.InsertAsync(underA, Ct);
        await session.InsertAsync(underB, Ct);

        // In depth first: the group A, what is under it, the group B, what is under it.
        Assert.Equal(
            new[] { branchA.Id, underA.Id },
            (await session.SelectInHierarchyAsync<Nomenclature>(top.Id, offset: 0, limit: 2, cancellationToken: Ct)).Select(element => element.Id).ToArray());
        Assert.Equal(
            new[] { branchB.Id, underB.Id },
            (await session.SelectInHierarchyAsync<Nomenclature>(top.Id, offset: 2, limit: 2, cancellationToken: Ct)).Select(element => element.Id).ToArray());

        // A page may cut a branch: what is under a group comes without the group.
        Assert.Equal(
            new[] { underA.Id, branchB.Id },
            (await session.SelectInHierarchyAsync<Nomenclature>(top.Id, offset: 1, limit: 2, cancellationToken: Ct)).Select(element => element.Id).ToArray());
        Assert.Equal(
            new[] { underB.Id },
            (await session.SelectInHierarchyAsync<Nomenclature>(top.Id, offset: 3, cancellationToken: Ct)).Select(element => element.Id).ToArray());

        // The page is cut from the rows the condition answers.
        Assert.Equal(
            new[] { branchB.Id },
            (await session.SelectInHierarchyAsync<Nomenclature>(top.Id, x => x.IsGroup, offset: 1, limit: 1, cancellationToken: Ct)).Select(element => element.Id).ToArray());

        // From the root the traversal goes through the whole catalog, and the condition keeps the page to the elements of this test.
        var jobs = new[] { new Job { Code = prefix + "1" }, new Job { Code = prefix + "2" } };
        await session.InsertAsync(jobs[0], Ct);
        await session.InsertAsync(jobs[1], Ct);
        var children = new[] { new Job { Code = prefix + "11", Parent = jobs[0].Id }, new Job { Code = prefix + "21", Parent = jobs[1].Id } };
        await session.InsertAsync(children[0], Ct);
        await session.InsertAsync(children[1], Ct);
        var codes = new[] { prefix + "1", prefix + "11", prefix + "2", prefix + "21" };

        Assert.Equal(
            new[] { children[0].Id, jobs[1].Id },
            (await session.SelectInHierarchyAsync<Job>(null, x => codes.Contains(x.Code), offset: 1, limit: 2, cancellationToken: Ct)).Select(job => job.Id).ToArray());
    }

    [Fact]
    public async Task An_element_written_or_deleted_before_the_place_of_a_page_shifts_the_rows_of_the_page_read_next()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore();
        await using var session = await store.OpenSessionAsync(Ct);
        var prefix = Code(7);
        foreach (var number in new[] { "1", "2", "3", "4" })
        {
            await session.InsertAsync(new Partner { Code = prefix + number }, Ct);
        }

        // A page is a place in the order of the catalog, not a set of elements.
        var first = await session.SelectAsync<Partner>(x => x.Code!.StartsWith(prefix), offset: 0, limit: 2, cancellationToken: Ct);
        var written = new Partner { Code = prefix + "0" };
        await session.InsertAsync(written, Ct);
        var second = await session.SelectAsync<Partner>(x => x.Code!.StartsWith(prefix), offset: 2, limit: 2, cancellationToken: Ct);
        await session.DeleteAsync<Partner>(written.Id, cancellationToken: Ct);
        await session.DeleteAsync<Partner>(first[0].Id, cancellationToken: Ct);
        var third = await session.SelectAsync<Partner>(x => x.Code!.StartsWith(prefix), offset: 2, limit: 2, cancellationToken: Ct);

        // What is written before the place repeats a row on the page read next; what is deleted there leaves a row never answered.
        Assert.Equal(new[] { prefix + "1", prefix + "2" }, first.Select(partner => partner.Code).ToArray());
        Assert.Equal(new[] { prefix + "2", prefix + "3" }, second.Select(partner => partner.Code).ToArray());
        Assert.Equal(new[] { prefix + "4" }, third.Select(partner => partner.Code).ToArray());
    }

    [Fact]
    public async Task The_pages_read_in_one_transaction_of_the_RepeatableRead_isolation_see_one_snapshot()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore();
        await using var session = await store.OpenSessionAsync(Ct);
        await using var other = await store.OpenSessionAsync(Ct);
        var prefix = Code(7);
        foreach (var number in new[] { "1", "2", "3", "4" })
        {
            await session.InsertAsync(new Partner { Code = prefix + number }, Ct);
        }

        // PostgreSQL keeps one snapshot for a whole transaction of this isolation level: what another session writes meanwhile is not in it.
        await session.BeginTransactionAsync(IsolationLevel.RepeatableRead, Ct);
        var first = await session.SelectAsync<Partner>(x => x.Code!.StartsWith(prefix), offset: 0, limit: 2, cancellationToken: Ct);
        await other.InsertAsync(new Partner { Code = prefix + "0" }, Ct);
        var second = await session.SelectAsync<Partner>(x => x.Code!.StartsWith(prefix), offset: 2, limit: 2, cancellationToken: Ct);
        await session.RollbackAsync(Ct);

        Assert.Equal(new[] { prefix + "1", prefix + "2" }, first.Select(partner => partner.Code).ToArray());
        Assert.Equal(new[] { prefix + "3", prefix + "4" }, second.Select(partner => partner.Code).ToArray());
    }

    [Fact]
    public async Task Many_elements_are_inserted_by_one_statement_and_get_their_versions()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore();
        await using var session = await store.OpenSessionAsync(Ct);
        var group = new Nomenclature { IsGroup = true, Description = "Lenses" };
        await session.InsertAsync(group, Ct);
        var prefix = Code(9);
        var lenses = new[]
        {
            new Nomenclature { Code = prefix + "1", Description = "Lens 50mm", Parent = group.Id, Article = "A-1", DefaultUnit = Guid.NewGuid(), Service = true },
            new Nomenclature { Code = prefix + "2", Description = "Lens 85mm", Parent = group.Id },
        };

        await session.InsertManyAsync(lenses, Ct);

        Assert.All(lenses, lens => Assert.NotEqual(Guid.Empty, lens.Id));
        Assert.All(lenses, lens => Assert.NotEqual(0L, lens.Version));
        var stored = await session.SelectByParentAsync<Nomenclature>(group.Id, cancellationToken: Ct);
        Assert.Equal(["Lens 50mm", "Lens 85mm"], stored.Select(element => element.Description).ToArray());
        Assert.Equal("A-1", stored[0].Article);
        Assert.Equal(lenses[0].DefaultUnit, stored[0].DefaultUnit);
        Assert.True(stored[0].Service);
        Assert.Null(stored[1].Article);
        Assert.False(stored[1].Service);
        Assert.Equal(lenses.Select(lens => lens.Version).ToArray(), stored.Select(element => element.Version).ToArray());

        // An empty set writes nothing, and opens no transaction for it.
        await session.InsertManyAsync<Nomenclature>([], Ct);
        Assert.Null(session.Transaction);

        // The tables are shared: what has a requisite the other tests count goes again.
        await session.DeleteManyAsync<Nomenclature>(lenses.Select(lens => (lens.Id, lens.Version)).ToArray(), Ct);
        await session.DeleteAsync<Nomenclature>(group.Id, cancellationToken: Ct);
    }

    [Fact]
    public async Task A_set_is_written_in_the_transaction_of_the_session()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore();
        await using var session = await store.OpenSessionAsync(Ct);
        await using var other = await store.OpenSessionAsync(Ct);
        var prefix = Code(7);
        await session.BeginTransactionAsync(cancellationToken: Ct);

        await session.InsertManyAsync([new Partner { Code = prefix + "1" }, new Partner { Code = prefix + "2" }], Ct);

        Assert.Empty(await other.SelectAsync<Partner>(x => x.Code!.StartsWith(prefix), cancellationToken: Ct));
        await session.CommitAsync(Ct);
        Assert.Equal(2, (await other.SelectAsync<Partner>(x => x.Code!.StartsWith(prefix), cancellationToken: Ct)).Count);
    }

    [Fact]
    public async Task One_refused_element_refuses_the_whole_set_and_the_exception_names_every_refused_element()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore();
        await using var session = await store.OpenSessionAsync(Ct);
        var taken = new Nomenclature { Code = Code(11), Description = "Taken" };
        await session.InsertAsync(taken, Ct);
        var good = new Nomenclature { Code = Code(11), Description = "Lens cap" };
        var orphan = new Nomenclature { Code = Code(11), Description = "Tripod", Parent = Guid.NewGuid() };
        var sameCode = new Nomenclature { Code = taken.Code, Description = "Again" };
        var sameId = new Nomenclature { Id = taken.Id, Code = Code(11), Description = "Twice" };

        var error = await Assert.ThrowsAsync<CatalogWriteException>(
            () => session.InsertManyAsync(new[] { good, orphan, sameCode, sameId }, Ct));

        Assert.Equal("nomenclature", error.CatalogName);
        Assert.Equal([orphan.Id, sameCode.Id, sameId.Id], error.Refused.Select(refusal => refusal.Id).ToArray());
        Assert.Equal($"The parent '{orphan.Parent}' of the element '{orphan.Id}' is not an element of the catalog 'nomenclature'.", error.Refused[0].Reason);
        Assert.Equal($"The code '{taken.Code}' of the element '{sameCode.Id}' is not unique in the catalog 'nomenclature'.", error.Refused[1].Reason);
        Assert.Equal(
            $"The element '{taken.Id}' is already stored in the catalog 'nomenclature': insert a new element, or update the stored one.",
            error.Refused[2].Reason);
        Assert.Same(orphan, error.Refused[0].Element);
        Assert.Equal(
            $"Nothing was written to the catalog 'nomenclature': 3 of 4 elements are refused. {error.Refused[0].Reason} {error.Refused[1].Reason} {error.Refused[2].Reason}",
            error.Message);
        Assert.Equal(0L, good.Version);
        Assert.Null(await session.GetAsync<Nomenclature>(good.Id, Ct));
        Assert.Equal("Taken", (await session.GetAsync<Nomenclature>(taken.Id, Ct))!.Description);
    }

    [Fact]
    public async Task A_refused_set_leaves_the_transaction_of_the_caller_usable()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore();
        await using var connection = new NpgsqlConnection(fixture.ConnectionString);
        await connection.OpenAsync(Ct);
        await using var transaction = await connection.BeginTransactionAsync(Ct);
        await using var session = await store.OpenSessionAsync(connection, transaction);
        var good = new Nomenclature { Code = Code(11) };

        // The statement raises no error of the database, so the transaction of the caller is not aborted.
        var error = await Assert.ThrowsAsync<CatalogWriteException>(
            () => session.InsertManyAsync(new[] { good, new Nomenclature { Code = Code(11), Parent = Guid.NewGuid() } }, Ct));

        Assert.Contains("is not an element of the catalog 'nomenclature'", Assert.Single(error.Refused).Reason);
        await session.InsertManyAsync(new[] { good }, Ct);
        await transaction.CommitAsync(Ct);
        await using var reader = await store.OpenSessionAsync(Ct);
        Assert.NotNull(await reader.GetAsync<Nomenclature>(good.Id, Ct));
    }

    [Fact]
    public async Task A_parent_written_in_the_same_set_is_refused_before_the_database_is_touched()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore();
        await using var session = await store.OpenSessionAsync(Ct);
        var prefix = Code(9);
        var group = new Nomenclature { Id = Guid.NewGuid(), IsGroup = true, Description = "Tripods" };
        var element = new Nomenclature { Code = prefix + "1", Parent = group.Id };

        var refused = await Assert.ThrowsAsync<CatalogWriteException>(() => session.InsertManyAsync(new[] { group, element }, Ct));

        Assert.Equal([element.Id], refused.Refused.Select(refusal => refusal.Id).ToArray());
        Assert.Contains("is written in the same set: write it first, then what goes under it", refused.Refused[0].Reason);
        Assert.Null(await session.GetAsync<Nomenclature>(group.Id, Ct));

        // The group goes first, then what goes under it.
        await session.InsertManyAsync(new[] { group }, Ct);
        await session.InsertManyAsync(new[] { element }, Ct);
        Assert.Equal(group.Id, (await session.GetAsync<Nomenclature>(element.Id, Ct))!.Parent);

        // An update of a set refers to nothing of the set either.
        var other = new Nomenclature { Id = Guid.NewGuid(), IsGroup = true };
        await session.InsertAsync(other, Ct);
        var moved = (await session.GetAsync<Nomenclature>(element.Id, Ct))!;
        var target = (await session.GetAsync<Nomenclature>(other.Id, Ct))!;
        moved.Parent = target.Id;
        var update = await Assert.ThrowsAsync<CatalogWriteException>(() => session.UpdateManyAsync(new[] { moved, target }, Ct));

        Assert.Equal([moved.Id], update.Refused.Select(refusal => refusal.Id).ToArray());
        Assert.Equal(group.Id, (await session.GetAsync<Nomenclature>(element.Id, Ct))!.Parent);
    }

    [Fact]
    public async Task Many_elements_are_updated_by_one_statement_and_one_changed_since_it_was_read_refuses_the_set()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore();
        await using var session = await store.OpenSessionAsync(Ct);
        await using var other = await store.OpenSessionAsync(Ct);
        var prefix = Code(7);
        var partners = Enumerable.Range(1, 3).Select(number => new Partner { Code = prefix + number, Lead = Guid.NewGuid() }).ToArray();
        await session.InsertManyAsync(partners, Ct);
        Expression<Func<Partner, bool>> mine = x => x.Code!.StartsWith(prefix);

        // Another session changes one of them after they were written.
        var changed = (await other.GetAsync<Partner>(partners[1].Id, Ct))!;
        changed.Lead = Guid.NewGuid();
        await other.UpdateAsync(changed, Ct);
        var lead = Guid.NewGuid();
        foreach (var partner in partners)
        {
            partner.Lead = lead;
        }

        var error = await Assert.ThrowsAsync<CatalogWriteException>(() => session.UpdateManyAsync(partners, Ct));

        Assert.Equal([partners[1].Id], error.Refused.Select(refusal => refusal.Id).ToArray());
        Assert.Contains("was changed by another session since it was read", error.Refused[0].Reason);
        Assert.NotEqual(lead, (await session.GetAsync<Partner>(partners[0].Id, Ct))!.Lead);

        // Read again, and the set goes through: every element carries the version of its written row.
        var again = await session.SelectAsync(mine, cancellationToken: Ct);
        foreach (var partner in again)
        {
            partner.Lead = lead;
        }

        await session.UpdateManyAsync(again, Ct);

        Assert.All(again, partner => Assert.NotEqual(0L, partner.Version));
        Assert.Equal([lead, lead, lead], (await session.SelectAsync(mine, cancellationToken: Ct)).Select(partner => partner.Lead).ToArray());
    }

    [Fact]
    public async Task A_set_of_moves_that_pass_alone_and_make_a_cycle_together_is_refused()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore();
        await using var session = await store.OpenSessionAsync(Ct);
        var prefix = Code(9);
        var a = new Nomenclature { Code = prefix + "1", IsGroup = true };
        var b = new Nomenclature { Code = prefix + "2", IsGroup = true };
        await session.InsertManyAsync(new[] { a, b }, Ct);
        var x = new Nomenclature { Code = prefix + "3", IsGroup = true, Parent = b.Id };
        var y = new Nomenclature { Code = prefix + "4", IsGroup = true, Parent = a.Id };
        await session.InsertManyAsync(new[] { x, y }, Ct);

        // A under X passes alone, as X is under B and not under A; B under Y passes alone, as Y is under A. Together they close a cycle.
        var aMoved = (await session.GetAsync<Nomenclature>(a.Id, Ct))!;
        var bMoved = (await session.GetAsync<Nomenclature>(b.Id, Ct))!;
        aMoved.Parent = x.Id;
        bMoved.Parent = y.Id;

        var error = await Assert.ThrowsAsync<CatalogWriteException>(() => session.UpdateManyAsync(new[] { aMoved, bMoved }, Ct));

        Assert.Equal([a.Id, b.Id], error.Refused.Select(refusal => refusal.Id).ToArray());
        Assert.All(error.Refused, refusal => Assert.Contains("is the element itself or below it", refusal.Reason));
        Assert.Null((await session.GetAsync<Nomenclature>(a.Id, Ct))!.Parent);
        Assert.Null((await session.GetAsync<Nomenclature>(b.Id, Ct))!.Parent);
    }

    [Fact]
    public async Task A_set_in_a_hierarchy_of_elements_is_checked_against_its_parent_and_against_the_series_within_it()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore();
        await using var session = await store.OpenSessionAsync(Ct);
        var parent = new Job { Id = Guid.NewGuid(), Code = Code(8) };
        var root = new Job { Code = Code(8) };
        await session.InsertManyAsync(new[] { parent, root }, Ct);
        var taken = new Job { Code = Code(8), Parent = parent.Id };
        await session.InsertAsync(taken, Ct);
        var under = new Job { Code = root.Code, Parent = parent.Id };

        // The code of an element of the root is a code of another series; the code of an element under the parent is not.
        // Only the element that fails a check is refused: the other one is not written because the set is a whole.
        var doubled = new Job { Code = taken.Code, Parent = parent.Id };
        var error = await Assert.ThrowsAsync<CatalogWriteException>(
            () => session.InsertManyAsync(new[] { under, doubled }, Ct));

        Assert.Equal(
            $"Nothing was written to the catalog 'jobs': 1 of 2 elements is refused. The code '{taken.Code}' of the element '{doubled.Id}' "
            + $"is not unique among the elements of the parent '{parent.Id}' in the catalog 'jobs'.",
            error.Message);
        Assert.Equal([doubled.Id], error.Refused.Select(refusal => refusal.Id).ToArray());
        Assert.Null(await session.GetAsync<Job>(under.Id, Ct));
        await session.InsertManyAsync(new[] { under }, Ct);

        // At the root the same code is taken: there it is another series.
        under = (await session.GetAsync<Job>(under.Id, Ct))!;
        under.Parent = null;
        var moved = await Assert.ThrowsAsync<CatalogWriteException>(() => session.UpdateManyAsync(new[] { under }, Ct));

        Assert.Equal($"The code '{root.Code}' of the element '{under.Id}' is not unique among the elements of the root of the catalog 'jobs'.", moved.Refused[0].Reason);
    }

    [Fact]
    public async Task Many_elements_are_deleted_by_one_statement_with_what_they_owned_and_one_refused_refuses_the_set()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore();
        await using var session = await store.OpenSessionAsync(Ct);
        var goods = Enumerable.Range(1, 3).Select(number => new Nomenclature { Code = Code(11) }).ToArray();
        await session.InsertManyAsync(goods, Ct);
        var units = goods.Select(good => new Unit { Code = Code(5), Description = "pcs", Owner = good.Id, Factor = 1m }).ToArray();
        await session.InsertManyAsync(units, Ct);
        var packages = units.Select(unit => new Package { Owner = unit.Id, Pieces = 12 }).ToArray();
        await session.InsertManyAsync(packages, Ct);
        var parent = new Nomenclature { Code = Code(11), IsGroup = true };
        await session.InsertAsync(parent, Ct);
        await session.InsertAsync(new Nomenclature { Code = Code(11), Parent = parent.Id }, Ct);
        var missing = Guid.NewGuid();
        var unitIds = units.Select(unit => unit.Id).ToArray();
        var packageIds = packages.Select(package => package.Id).ToArray();
        Expression<Func<Unit, bool>> theirUnits = x => unitIds.Contains(x.Id);
        Expression<Func<Package, bool>> theirPackages = x => packageIds.Contains(x.Id);

        var error = await Assert.ThrowsAsync<CatalogWriteException>(() => session.DeleteManyAsync<Nomenclature>(
            [(goods[0].Id, goods[0].Version), (goods[1].Id, 0L), (parent.Id, 0L), (missing, 0L)], Ct));

        Assert.Equal([parent.Id, missing], error.Refused.Select(refusal => refusal.Id).ToArray());
        Assert.Equal(
            $"The element '{parent.Id}' of the catalog 'nomenclature' has elements or groups under it and cannot be deleted: "
            + "delete what is under it first.",
            error.Refused[0].Reason);
        Assert.Equal($"The element '{missing}' is not stored in the catalog 'nomenclature'.", error.Refused[1].Reason);
        Assert.Null(error.Refused[0].Element);
        Assert.Equal(3, (await session.SelectAsync(theirUnits, cancellationToken: Ct)).Count);

        await session.DeleteManyAsync<Nomenclature>([(goods[0].Id, goods[0].Version), (goods[1].Id, 0L)], Ct);

        Assert.Null(await session.GetAsync<Nomenclature>(goods[0].Id, Ct));
        Assert.Null(await session.GetAsync<Nomenclature>(goods[1].Id, Ct));
        Assert.Equal([units[2].Id], (await session.SelectAsync(theirUnits, cancellationToken: Ct)).Select(unit => unit.Id).ToArray());
        Assert.Equal([packages[2].Id], (await session.SelectAsync(theirPackages, cancellationToken: Ct)).Select(package => package.Id).ToArray());

        // A version read before another change refuses the element, and one row of the set twice is refused before the database is touched.
        var stale = (await session.GetAsync<Nomenclature>(goods[2].Id, Ct))!;
        await session.SetDeletionMarkAsync<Nomenclature>(goods[2].Id, cancellationToken: Ct);
        var changed = await Assert.ThrowsAsync<CatalogWriteException>(
            () => session.DeleteManyAsync<Nomenclature>([(goods[2].Id, stale.Version)], Ct));
        var twice = await Assert.ThrowsAsync<CatalogWriteException>(
            () => session.DeleteManyAsync<Nomenclature>([(goods[2].Id, 0L), (goods[2].Id, 0L)], Ct));

        Assert.Contains("was changed by another session since it was read", Assert.Single(changed.Refused).Reason);
        // Both rows of one id are refused: one id, one element.
        Assert.Equal(2, twice.Refused.Count);
        Assert.All(twice.Refused, refusal => Assert.Equal(
            $"The set has more than one element with the id '{goods[2].Id}' in the catalog 'nomenclature': one id, one element.",
            refusal.Reason));
        Assert.NotNull(await session.GetAsync<Unit>(units[2].Id, Ct));
    }

    [Fact]
    public async Task A_set_with_enumerations_and_nulls_is_written_as_arrays()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore();
        await using var session = await store.OpenSessionAsync(Ct);
        var prefix = Code(7);
        var offers = new[]
        {
            new Offer { Code = prefix + "1", Description = "Repair", Kind = OfferKind.Work, Delivery = DeliveryWay.Courier },
            new Offer { Code = prefix + "2", Description = "Delivery", Kind = OfferKind.Service, Delivery = null },
        };

        await session.InsertManyAsync(offers, Ct);
        var stored = await session.SelectAsync<Offer>(x => x.Code!.StartsWith(prefix), cancellationToken: Ct);

        Assert.Equal([OfferKind.Work, OfferKind.Service], stored.Select(offer => offer.Kind).ToArray());
        Assert.Equal([DeliveryWay.Courier, (DeliveryWay?)null], stored.Select(offer => offer.Delivery).Cast<DeliveryWay?>().ToArray());
    }

    [Fact]
    public async Task An_element_is_moved_under_another_parent_with_what_is_under_it_and_only_the_element_is_written()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore();
        await using var session = await store.OpenSessionAsync(Ct);
        var prefix = Code(8);
        var old = new Nomenclature { Code = prefix + "01", Description = "Old", IsGroup = true };
        var optics = new Nomenclature { Code = prefix + "02", Description = "Optics", IsGroup = true };
        await session.InsertManyAsync([old, optics], Ct);
        var moved = new Nomenclature { Code = prefix + "03", Description = "Moved", IsGroup = true, Parent = old.Id, Article = "A-1" };
        await session.InsertAsync(moved, Ct);
        var lens = new Nomenclature { Code = prefix + "04", Description = "Lens", Parent = moved.Id };
        var filters = new Nomenclature { Code = prefix + "05", Description = "Filters", IsGroup = true, Parent = moved.Id };
        await session.InsertManyAsync([lens, filters], Ct);
        var polarizer = new Nomenclature { Code = prefix + "06", Parent = filters.Id };
        await session.InsertAsync(polarizer, Ct);

        // The branch and its root are read before the move, each with the version of its row.
        var under = await session.SelectInHierarchyAsync<Nomenclature>(moved.Id, cancellationToken: Ct);
        var read = (await session.GetAsync<Nomenclature>(moved.Id, Ct))!;

        await session.MoveAsync<Nomenclature>(moved.Id, optics.Id, cancellationToken: Ct);

        // The whole branch stands under the new parent, in depth first, and nothing is left under the old one.
        Assert.Equal([moved.Id, lens.Id, filters.Id, polarizer.Id], (await session.SelectInHierarchyAsync<Nomenclature>(optics.Id, cancellationToken: Ct)).Select(element => element.Id).ToArray());
        Assert.Equal([moved.Id], (await session.SelectByParentAsync<Nomenclature>(optics.Id, cancellationToken: Ct)).Select(element => element.Id).ToArray());
        Assert.Empty(await session.SelectByParentAsync<Nomenclature>(old.Id, cancellationToken: Ct));
        var after = await session.SelectInHierarchyAsync<Nomenclature>(moved.Id, cancellationToken: Ct);
        Assert.Equal(under.Select(element => element.Version), after.Select(element => element.Version));

        // What is under the moved element was not written: an object read before the move is written by an update without being read again.
        polarizer = under.Single(element => element.Id == polarizer.Id);
        polarizer.Description = "Polarizer 72mm";
        await session.UpdateAsync(polarizer, Ct);

        // The moved element was: an object read before the move is refused by an update. Nothing else of it was written.
        read.Description = "Changed";
        var stale = await Assert.ThrowsAsync<InvalidOperationException>(() => session.UpdateAsync(read, Ct));
        var stored = (await session.GetAsync<Nomenclature>(moved.Id, Ct))!;
        Assert.Contains("was changed by another session since it was read", stale.Message);
        Assert.Equal("Moved", stored.Description);
        Assert.Equal("A-1", stored.Article);
        Assert.Equal("Polarizer 72mm", (await session.GetAsync<Nomenclature>(polarizer.Id, Ct))!.Description);
    }

    [Fact]
    public async Task An_element_and_a_group_with_what_is_under_it_are_moved_to_the_root()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore();
        await using var session = await store.OpenSessionAsync(Ct);
        var group = new Nomenclature { Code = Code(11), IsGroup = true };
        await session.InsertAsync(group, Ct);
        var inner = new Nomenclature { Code = Code(11), IsGroup = true, Parent = group.Id };
        var lens = new Nomenclature { Code = Code(11), Parent = group.Id };
        await session.InsertManyAsync([inner, lens], Ct);
        var child = new Nomenclature { Code = Code(11), Parent = inner.Id };
        await session.InsertAsync(child, Ct);

        await session.MoveAsync<Nomenclature>(lens.Id, null, cancellationToken: Ct);
        await session.MoveAsync<Nomenclature>(inner.Id, null, cancellationToken: Ct);

        Assert.Null((await session.GetAsync<Nomenclature>(lens.Id, Ct))!.Parent);
        Assert.Null((await session.GetAsync<Nomenclature>(inner.Id, Ct))!.Parent);
        Assert.Equal([child.Id], (await session.SelectByParentAsync<Nomenclature>(inner.Id, cancellationToken: Ct)).Select(element => element.Id).ToArray());
        Assert.Empty(await session.SelectByParentAsync<Nomenclature>(group.Id, cancellationToken: Ct));
    }

    [Fact]
    public async Task A_move_refuses_an_element_that_is_not_stored_or_that_is_of_another_version_than_the_one_given()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore();
        await using var session = await store.OpenSessionAsync(Ct);
        var group = new Nomenclature { Code = Code(11), IsGroup = true };
        await session.InsertAsync(group, Ct);
        var element = new Nomenclature { Code = Code(11) };
        await session.InsertAsync(element, Ct);
        var stale = element.Version;
        var read = (await session.GetAsync<Nomenclature>(element.Id, Ct))!;
        read.Description = "Changed";
        await session.UpdateAsync(read, Ct);

        var absent = await Assert.ThrowsAsync<InvalidOperationException>(() => session.MoveAsync<Nomenclature>(Guid.NewGuid(), group.Id, cancellationToken: Ct));
        var changed = await Assert.ThrowsAsync<InvalidOperationException>(() => session.MoveAsync<Nomenclature>(element.Id, group.Id, stale, cancellationToken: Ct));

        Assert.Contains("is not stored in the catalog 'nomenclature'", absent.Message);
        Assert.Contains("was changed by another session since it was read", changed.Message);
        Assert.Null((await session.GetAsync<Nomenclature>(element.Id, Ct))!.Parent);

        // The version of the last write passes, and zero looks at no version.
        await session.MoveAsync<Nomenclature>(element.Id, group.Id, read.Version, cancellationToken: Ct);
        Assert.Equal(group.Id, (await session.GetAsync<Nomenclature>(element.Id, Ct))!.Parent);
        await session.MoveAsync<Nomenclature>(element.Id, null, cancellationToken: Ct);
        Assert.Null((await session.GetAsync<Nomenclature>(element.Id, Ct))!.Parent);
    }

    [Fact]
    public async Task A_move_under_a_missing_parent_an_element_or_its_own_descendant_is_refused_and_nothing_changes()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore();
        await using var session = await store.OpenSessionAsync(Ct);
        var prefix = Code(8);
        var top = new Nomenclature { Code = prefix + "1", IsGroup = true };
        await session.InsertAsync(top, Ct);
        var middle = new Nomenclature { Code = prefix + "2", IsGroup = true, Parent = top.Id };
        await session.InsertAsync(middle, Ct);
        var bottom = new Nomenclature { Code = prefix + "3", IsGroup = true, Parent = middle.Id };
        await session.InsertAsync(bottom, Ct);
        var plain = new Nomenclature { Code = prefix + "4" };
        await session.InsertAsync(plain, Ct);
        var missing = Guid.NewGuid();

        var noParent = await Assert.ThrowsAsync<InvalidOperationException>(() => session.MoveAsync<Nomenclature>(bottom.Id, missing, cancellationToken: Ct));
        var notGroup = await Assert.ThrowsAsync<InvalidOperationException>(() => session.MoveAsync<Nomenclature>(bottom.Id, plain.Id, cancellationToken: Ct));
        var below = await Assert.ThrowsAsync<InvalidOperationException>(() => session.MoveAsync<Nomenclature>(top.Id, bottom.Id, cancellationToken: Ct));
        var itself = await Assert.ThrowsAsync<InvalidOperationException>(() => session.MoveAsync<Nomenclature>(top.Id, top.Id, cancellationToken: Ct));

        Assert.Equal($"The parent '{missing}' of the element '{bottom.Id}' is not an element of the catalog 'nomenclature'.", noParent.Message);
        Assert.Equal(
            $"The parent '{plain.Id}' of the element '{bottom.Id}' is not a group of the catalog 'nomenclature': only a group can be a parent there.",
            notGroup.Message);
        Assert.Equal(
            $"The parent '{bottom.Id}' of the element '{top.Id}' is the element itself or below it in the catalog 'nomenclature': an element cannot be its own ancestor.",
            below.Message);
        Assert.Equal(
            $"The parent '{top.Id}' of the element '{top.Id}' is the element itself or below it in the catalog 'nomenclature': an element cannot be its own ancestor.",
            itself.Message);
        Assert.Equal([middle.Id, bottom.Id], (await session.SelectInHierarchyAsync<Nomenclature>(top.Id, cancellationToken: Ct)).Select(element => element.Id).ToArray());

        // Under another group that is not below it the group moves.
        await session.MoveAsync<Nomenclature>(bottom.Id, top.Id, cancellationToken: Ct);
        Assert.Equal(new[] { middle.Id, bottom.Id }.OrderBy(id => id).ToArray(),
            (await session.SelectByParentAsync<Nomenclature>(top.Id, cancellationToken: Ct)).Select(element => element.Id).OrderBy(id => id).ToArray());
    }

    [Fact]
    public async Task A_move_in_an_owned_catalog_needs_a_parent_of_the_owner_of_the_element()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore();
        await using var session = await store.OpenSessionAsync(Ct);
        var partner = new Partner { Code = Code(9) };
        var other = new Partner { Code = Code(9) };
        await session.InsertManyAsync([partner, other], Ct);
        var folder = new Contract { Code = Code(7), IsGroup = true, Owner = partner.Id };
        var foreign = new Contract { Code = Code(7), IsGroup = true, Owner = other.Id };
        await session.InsertManyAsync([folder, foreign], Ct);
        var supply = new Contract { Code = Code(7), Owner = partner.Id, Signed = new DateOnly(2026, 1, 2) };
        await session.InsertAsync(supply, Ct);

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => session.MoveAsync<Contract>(supply.Id, foreign.Id, cancellationToken: Ct));

        Assert.Equal(
            $"The parent '{foreign.Id}' of the element '{supply.Id}' has another owner in the catalog 'contracts': an element and its parent have one owner.",
            refused.Message);
        Assert.Null((await session.GetAsync<Contract>(supply.Id, Ct))!.Parent);

        // Under a folder of its owner the element stands, and keeps its owner and its requisites.
        await session.MoveAsync<Contract>(supply.Id, folder.Id, cancellationToken: Ct);
        var stored = (await session.GetAsync<Contract>(supply.Id, Ct))!;
        Assert.Equal(folder.Id, stored.Parent);
        Assert.Equal(partner.Id, stored.Owner);
        Assert.Equal(new DateOnly(2026, 1, 2), stored.Signed);
    }

    [Fact]
    public async Task A_move_under_a_parent_where_the_code_is_taken_is_refused_by_the_code_series_within_the_parent()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore();
        await using var session = await store.OpenSessionAsync(Ct);
        // The code of a job has at most 8 characters: the roots take 7 and a digit, and what stands under them the 8.
        var prefix = Code(7);
        var code = Code(8);
        var first = new Job { Code = prefix + "1" };
        var second = new Job { Code = prefix + "2" };
        await session.InsertManyAsync([first, second], Ct);
        var taken = new Job { Code = code, Parent = second.Id };
        await session.InsertAsync(taken, Ct);
        var mover = new Job { Code = code, Parent = first.Id };
        await session.InsertAsync(mover, Ct);
        var atRoot = new Job { Code = code };
        await session.InsertAsync(atRoot, Ct);

        // Without a transaction of the session the move had one of its own, which is gone with the error.
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => session.MoveAsync<Job>(mover.Id, second.Id, cancellationToken: Ct));
        var toRoot = await Assert.ThrowsAsync<InvalidOperationException>(() => session.MoveAsync<Job>(mover.Id, null, cancellationToken: Ct));

        Assert.Equal($"The code of the element '{mover.Id}' of the catalog 'jobs' is not unique among the elements of the parent '{second.Id}' in the catalog 'jobs'.", refused.Message);
        Assert.Equal($"The code of the element '{mover.Id}' of the catalog 'jobs' is not unique among the elements of the root of the catalog 'jobs'.", toRoot.Message);
        Assert.Equal(first.Id, (await session.GetAsync<Job>(mover.Id, Ct))!.Parent);

        // Inside a transaction the violation aborted it, as that of a write of one element does.
        await session.BeginTransactionAsync(cancellationToken: Ct);
        var inside = await Assert.ThrowsAsync<InvalidOperationException>(() => session.MoveAsync<Job>(mover.Id, second.Id, cancellationToken: Ct));
        Assert.Contains("The transaction is aborted: roll it back.", inside.Message);
        await session.RollbackAsync(Ct);
        Assert.Equal(first.Id, (await session.GetAsync<Job>(mover.Id, Ct))!.Parent);
    }

    [Fact]
    public async Task A_move_runs_in_the_transaction_of_the_session_and_rolls_back_with_it()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore();
        await using var session = await store.OpenSessionAsync(Ct);
        await using var other = await store.OpenSessionAsync(Ct);
        var group = new Nomenclature { Code = Code(11), IsGroup = true };
        var target = new Nomenclature { Code = Code(11), IsGroup = true };
        await session.InsertManyAsync([group, target], Ct);
        var element = new Nomenclature { Code = Code(11), Parent = group.Id };
        await session.InsertAsync(element, Ct);

        await session.BeginTransactionAsync(cancellationToken: Ct);
        await session.MoveAsync<Nomenclature>(element.Id, target.Id, cancellationToken: Ct);

        // Another session sees nothing of a transaction that is not committed.
        Assert.Equal(group.Id, (await other.GetAsync<Nomenclature>(element.Id, Ct))!.Parent);
        await session.RollbackAsync(Ct);
        Assert.Equal(group.Id, (await session.GetAsync<Nomenclature>(element.Id, Ct))!.Parent);

        await session.BeginTransactionAsync(cancellationToken: Ct);
        await session.MoveAsync<Nomenclature>(element.Id, target.Id, cancellationToken: Ct);
        await session.CommitAsync(Ct);
        Assert.Equal(target.Id, (await other.GetAsync<Nomenclature>(element.Id, Ct))!.Parent);
    }

    [Fact]
    public async Task A_flat_catalog_refuses_a_move_and_the_session_goes_on()
    {
        Assert.SkipUnless(fixture.Available, "PostgreSQL is not available");
        await using var store = fixture.CreateStore();
        await using var session = await store.OpenSessionAsync(Ct);
        var description = "Flat " + Code(8);
        var element = new Country { Description = description };
        await session.InsertAsync(element, Ct);

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => session.MoveAsync<Country>(element.Id, null, cancellationToken: Ct));

        Assert.Equal("'Infobase.Tests.Samples.Country' is not hierarchical, so it has no parents: MoveAsync needs a hierarchical catalog.", refused.Message);
        Assert.Null(session.Transaction);
        Assert.Equal(description, (await session.GetAsync<Country>(element.Id, Ct))!.Description);
    }

    // A code of a length with a random start: unique over the runs on one server.
    private static string Code(int length) => Guid.NewGuid().ToString("N").Substring(0, length);
}
