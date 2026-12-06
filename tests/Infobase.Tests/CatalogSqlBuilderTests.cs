using System.Linq.Expressions;
using Infobase.Catalogs;
using Infobase.Tests.Samples;
using Npgsql;

namespace Infobase.Tests;

public sealed class CatalogSqlBuilderTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly Guid Id = Guid.Parse("11111111-1111-1111-1111-111111111111");

    private static readonly Guid Parent = Guid.Parse("22222222-2222-2222-2222-222222222222");

    private static readonly Guid Owner = Guid.Parse("33333333-3333-3333-3333-333333333333");

    // A second element of a set.
    private static readonly Guid Other = Guid.Parse("44444444-4444-4444-4444-444444444444");

    // The version of an element as it was read.
    private const long Read = 7;

    private const string NomenclatureColumns = "\"id\", \"code\", \"description\", \"parent\", \"is_group\", \"deletion_mark\", \"article\", \"default_unit\", \"service\"";

    // Every reader answers the version of the row after the columns of the catalog.
    private const string Version = "(\"xmin\"::text)::bigint AS \"version\"";

    // Every insert and update answers the version of the written row.
    private const string Returning = "RETURNING (\"xmin\"::text)::bigint";

    private const string Above = """
        WITH RECURSIVE "above" AS (
            SELECT "id", "parent" FROM "cat"."nomenclature" WHERE "id" = @p3
            UNION ALL
            SELECT "element"."id", "element"."parent" FROM "cat"."nomenclature" "element"
                JOIN "above" ON "element"."id" = "above"."parent"
        ) CYCLE "id" SET "visited" TO true DEFAULT false USING "trail"
        """;

    private static InfobaseStore CreateStore() => new(options => options
        .WithConnectionString("Host=localhost")
        .Catalog<Nomenclature>()
        .Catalog<Unit>()
        .Catalog<Package>()
        .Catalog<Job>()
        .Catalog<Country>()
        .Catalog<Partner>()
        .Catalog<Contract>()
        .Catalog<Bare>()
        .Catalog<Label>()
        .Catalog<Offer>()
        .Catalog<Warehouse>()
        .Catalog<Division>()
        .Catalog<Project>()
        .Catalog<Currency>()
        .Catalog<Category>()
        .Catalog<Vehicle>()
        .Catalog<Wheel>()
        .Catalog<Tread>()
        .Catalog<Depot>()
        .Catalog<Forklift>());

    private static Nomenclature Lens() => new()
    {
        Id = Id,
        Code = "00000000001",
        Description = "Lens",
        Parent = Parent,
        Article = "A-1",
        DefaultUnit = Owner,
        Service = true,
        Version = Read,
    };

    [Fact]
    public void An_element_is_read_by_its_id_with_its_version()
    {
        using var store = CreateStore();

        var statement = store.Sql.Get<Nomenclature>(Id);

        Assert.Equal($"""
            SELECT {NomenclatureColumns}, {Version}
            FROM "cat"."nomenclature"
            WHERE "id" = @p0
            """, statement.Text);
        Assert.Equal(new object?[] { Id }, statement.Parameters.Select(parameter => parameter.Value).ToArray());
    }

    [Fact]
    public void A_code_is_found_within_its_owner()
    {
        using var store = CreateStore();

        var statement = store.Sql.FindByCode<Unit>("00001", Owner);

        Assert.Equal($"""
            SELECT "id", "code", "description", "owner", "deletion_mark", "factor", {Version}
            FROM "cat"."units"
            WHERE "code" = @p0 AND "owner" = @p1
            ORDER BY "code", "id"
            LIMIT 1
            """, statement.Text);
        Assert.Equal(new object?[] { "00001", Owner }, statement.Parameters.Select(parameter => parameter.Value).ToArray());
    }

    [Fact]
    public void A_code_of_the_series_within_a_parent_is_found_within_the_parent_and_null_is_the_root()
    {
        using var store = CreateStore();

        Assert.Contains("WHERE \"code\" = @p0 AND \"parent\" = @p1", store.Sql.FindByCode<Job>("A", parent: Parent).Text);
        Assert.Contains("WHERE \"code\" = @p0 AND \"parent\" IS NULL", store.Sql.FindByCode<Job>("A").Text);
    }

    [Fact]
    public void A_code_of_the_series_of_the_whole_catalog_is_found_by_the_code_alone()
    {
        using var store = CreateStore();

        Assert.Contains("WHERE \"code\" = @p0\n", store.Sql.FindByCode<Nomenclature>("00000000001").Text);
        Assert.Contains("WHERE \"code\" = @p0 AND \"parent\" = @p1", store.Sql.FindByCode<Nomenclature>("00000000001", parent: Parent).Text);
    }

    [Fact]
    public void A_description_is_found_by_it_alone()
    {
        using var store = CreateStore();

        Assert.Equal($"""
            SELECT "id", "description", "deletion_mark", {Version}
            FROM "cat"."countries"
            WHERE "description" = @p0
            ORDER BY "description", "id"
            LIMIT 1
            """, store.Sql.FindByDescription<Country>("Belarus").Text);
    }

    [Fact]
    public void A_search_needs_a_catalog_with_a_code_or_a_description()
    {
        using var store = CreateStore();

        Assert.Contains("has no code",
            Assert.Throws<InvalidOperationException>(() => store.Sql.FindByCode<Country>("A")).Message);
        Assert.Contains("has no description",
            Assert.Throws<InvalidOperationException>(() => store.Sql.FindByDescription<Bare>("Lens")).Message);
    }

    [Fact]
    public void The_series_within_an_owner_needs_the_owner_to_find_a_code()
    {
        using var store = CreateStore();

        Assert.Contains("unique within an owner",
            Assert.Throws<InvalidOperationException>(() => store.Sql.FindByCode<Unit>("00001")).Message);
    }

    [Fact]
    public void A_scope_the_catalog_does_not_store_is_rejected()
    {
        using var store = CreateStore();

        Assert.Contains("has no owner",
            Assert.Throws<InvalidOperationException>(() => store.Sql.FindByCode<Nomenclature>("00000000001", Owner)).Message);
        Assert.Contains("is not hierarchical",
            Assert.Throws<InvalidOperationException>(() => store.Sql.FindByCode<Unit>("00001", parent: Parent)).Message);
    }

    [Fact]
    public void The_elements_of_a_catalog_are_selected_with_a_condition_and_in_its_order()
    {
        using var store = CreateStore();

        var statement = store.Sql.Select<Partner>(x => x.Code == "A" && x.Lead == Owner);

        Assert.Equal($"""
            SELECT "id", "code", "description", "deletion_mark", "manager_id", {Version}
            FROM "cat"."partners"
            WHERE (("code" = @p0) AND ("manager_id" = @p1))
            ORDER BY "code", "id"
            """, statement.Text);
        Assert.Equal(new object?[] { "A", Owner }, statement.Parameters.Select(parameter => parameter.Value).ToArray());
    }

    [Fact]
    public void Without_a_condition_every_element_is_selected_and_a_catalog_without_a_code_is_ordered_by_its_description()
    {
        using var store = CreateStore();

        Assert.Equal($"""
            SELECT "id", "description", "deletion_mark", {Version}
            FROM "cat"."countries"
            ORDER BY "description", "id"
            """, store.Sql.Select<Country>().Text);
    }

    [Fact]
    public void The_children_of_a_parent_are_selected_directly_and_null_is_the_root()
    {
        using var store = CreateStore();

        Assert.Equal($"""
            SELECT {NomenclatureColumns}, {Version}
            FROM "cat"."nomenclature"
            WHERE "parent" = @p0
            ORDER BY COALESCE("code", ''), "description", "id"
            """, store.Sql.SelectByParent<Nomenclature>(Parent).Text);
        Assert.Contains("WHERE \"parent\" IS NULL", store.Sql.SelectByParent<Nomenclature>().Text);
    }

    [Fact]
    public void The_elements_of_an_owner_are_selected_by_it()
    {
        using var store = CreateStore();

        var statement = store.Sql.SelectByOwner<Package>(Owner);

        Assert.Equal($"""
            SELECT "id", "description", "owner", "deletion_mark", "pieces", {Version}
            FROM "cat"."packages"
            WHERE "owner" = @p0
            ORDER BY "description", "id"
            """, statement.Text);
    }

    [Fact]
    public void A_flat_catalog_has_no_parents_and_an_unowned_one_has_no_owner()
    {
        using var store = CreateStore();

        Assert.Contains("is not hierarchical",
            Assert.Throws<InvalidOperationException>(() => store.Sql.SelectByParent<Country>()).Message);
        Assert.Contains("is not hierarchical",
            Assert.Throws<InvalidOperationException>(() => store.Sql.SelectInHierarchy<Unit>(Parent)).Message);
        Assert.Contains("has no owner",
            Assert.Throws<InvalidOperationException>(() => store.Sql.SelectByOwner<Country>(Owner)).Message);
    }

    [Fact]
    public void The_hierarchy_under_a_parent_is_read_in_depth_first_order()
    {
        using var store = CreateStore();

        var statement = store.Sql.SelectInHierarchy<Nomenclature>(Parent);

        Assert.Equal($"""
            WITH RECURSIVE "tree" AS (
                SELECT {NomenclatureColumns}, {Version}, ARRAY[COALESCE("code", ''), "description", "id"::text] AS "path"
                FROM "cat"."nomenclature"
                WHERE "parent" = @p0
                UNION ALL
                SELECT "element"."id", "element"."code", "element"."description", "element"."parent", "element"."is_group", "element"."deletion_mark", "element"."article", "element"."default_unit", "element"."service", ("element"."xmin"::text)::bigint, "tree"."path" || ARRAY[COALESCE("element"."code", ''), "element"."description", "element"."id"::text]
                FROM "cat"."nomenclature" "element"
                    JOIN "tree" ON "element"."parent" = "tree"."id"
            ) CYCLE "id" SET "visited" TO true DEFAULT false USING "trail"
            SELECT {NomenclatureColumns}, "version"
            FROM "tree"
            WHERE NOT "visited"
            ORDER BY "path"
            """, statement.Text);
    }

    [Fact]
    public void The_whole_hierarchy_is_read_from_the_root_and_a_catalog_without_a_code_is_ordered_by_its_description()
    {
        using var store = CreateStore();

        var statement = store.Sql.SelectInHierarchy<Job>();

        Assert.Contains("WHERE \"parent\" IS NULL", statement.Text);
        Assert.Contains("ARRAY[\"code\", \"id\"::text] AS \"path\"", statement.Text);
        Assert.Empty(statement.Parameters);
    }

    [Fact]
    public void A_row_without_a_code_comes_first_by_its_description_as_if_its_code_were_empty()
    {
        using var store = CreateStore();

        // A group may have no code, and a catalog with groups orders its rows by that empty code first.
        Assert.Contains("ORDER BY COALESCE(\"code\", ''), \"description\", \"id\"", store.Sql.Select<Nomenclature>().Text);
        Assert.Contains("ORDER BY COALESCE(\"code\", ''), \"description\", \"id\"", store.Sql.SelectByParent<Nomenclature>().Text);
        Assert.Contains("ARRAY[COALESCE(\"code\", ''), \"description\", \"id\"::text] AS \"path\"", store.Sql.SelectInHierarchy<Nomenclature>().Text);

        // A catalog without groups has no row without a code, and keeps its order by the code.
        Assert.Contains("ORDER BY \"code\", \"id\"", store.Sql.Select<Job>().Text);
        Assert.Contains("ARRAY[\"code\", \"id\"::text] AS \"path\"", store.Sql.SelectInHierarchy<Job>().Text);
    }

    [Fact]
    public void A_catalog_with_groups_and_a_code_and_no_description_orders_its_rows_by_the_code_alone()
    {
        using var store = new InfobaseStore(options => options
            .WithConnectionString("Host=localhost")
            .Catalog<Terse>());

        Assert.Contains("ORDER BY COALESCE(\"code\", ''), \"id\"", store.Sql.Select<Terse>().Text);
        Assert.Contains("ARRAY[COALESCE(\"code\", ''), \"id\"::text] AS \"path\"", store.Sql.SelectInHierarchy<Terse>().Text);
        Assert.Contains("\"ux_terse_code\" ON \"cat\".\"terse\" (\"code\") NULLS NOT DISTINCT WHERE \"code\" IS NOT NULL;", store.Sql.CreateScript());
    }

    [Fact]
    public void The_elements_under_a_parent_and_of_an_owner_are_selected_by_a_condition()
    {
        using var store = CreateStore();

        Assert.Equal($"""
            SELECT {NomenclatureColumns}, {Version}
            FROM "cat"."nomenclature"
            WHERE "parent" = @p0 AND "is_group"
            ORDER BY COALESCE("code", ''), "description", "id"
            """, store.Sql.SelectByParent<Nomenclature>(Parent, x => x.IsGroup).Text);
        Assert.Contains("WHERE \"parent\" IS NULL AND \"is_group\"", store.Sql.SelectByParent<Nomenclature>(condition: x => x.IsGroup).Text);
        Assert.Equal($"""
            SELECT "id", "description", "owner", "deletion_mark", "pieces", {Version}
            FROM "cat"."packages"
            WHERE "owner" = @p0 AND ("pieces" > @p1)
            ORDER BY "description", "id"
            """, store.Sql.SelectByOwner<Package>(Owner, x => x.Pieces > 0).Text);
    }

    [Fact]
    public void The_hierarchy_under_a_parent_is_read_by_a_condition_through_the_whole_tree()
    {
        using var store = CreateStore();

        var statement = store.Sql.SelectInHierarchy<Nomenclature>(Parent, x => !x.DeletionMark);

        // The condition selects the rows that are answered; the traversal still goes through every row.
        Assert.StartsWith(
            "WITH RECURSIVE \"tree\" AS (\n    SELECT " + NomenclatureColumns + ", " + Version + ", ARRAY[COALESCE(\"code\", ''), \"description\", \"id\"::text] AS \"path\"\n"
            + "    FROM \"cat\".\"nomenclature\"\n    WHERE \"parent\" = @p0\n",
            statement.Text);
        Assert.EndsWith("WHERE NOT \"visited\" AND NOT (\"deletion_mark\")\nORDER BY \"path\"", statement.Text);
    }

    [Fact]
    public void A_page_of_a_catalog_is_cut_from_its_rows_in_the_order_of_the_catalog()
    {
        using var store = CreateStore();

        var statement = store.Sql.Select<Partner>(x => x.Lead == Owner, offset: 40, limit: 20);

        Assert.Equal($"""
            SELECT "id", "code", "description", "deletion_mark", "manager_id", {Version}
            FROM "cat"."partners"
            WHERE ("manager_id" = @p0)
            ORDER BY "code", "id"
            LIMIT @p1
            OFFSET @p2
            """, statement.Text);
        Assert.Equal(new object?[] { Owner, 20, 40 }, statement.Parameters.Select(parameter => parameter.Value).ToArray());
    }

    [Fact]
    public void A_limit_alone_answers_the_first_rows_and_an_offset_alone_answers_every_row_from_its_place()
    {
        using var store = CreateStore();

        var first = store.Sql.Select<Country>(limit: 20);
        var rest = store.Sql.Select<Country>(offset: 40);

        Assert.EndsWith("ORDER BY \"description\", \"id\"\nLIMIT @p0", first.Text);
        Assert.Equal(new object?[] { 20 }, first.Parameters.Select(parameter => parameter.Value).ToArray());
        Assert.EndsWith("ORDER BY \"description\", \"id\"\nOFFSET @p0", rest.Text);
        Assert.Equal(new object?[] { 40 }, rest.Parameters.Select(parameter => parameter.Value).ToArray());

        // The first page carries no offset: zero is where every reader starts.
        Assert.Equal(first.Text, store.Sql.Select<Country>(offset: 0, limit: 20).Text);
    }

    [Fact]
    public void The_children_of_a_parent_and_the_elements_of_an_owner_are_paged()
    {
        using var store = CreateStore();

        var children = store.Sql.SelectByParent<Nomenclature>(offset: 1, limit: 2);
        var owned = store.Sql.SelectByOwner<Package>(Owner, x => x.Pieces > 0, offset: 3, limit: 2);

        Assert.Equal($"""
            SELECT {NomenclatureColumns}, {Version}
            FROM "cat"."nomenclature"
            WHERE "parent" IS NULL
            ORDER BY COALESCE("code", ''), "description", "id"
            LIMIT @p0
            OFFSET @p1
            """, children.Text);
        Assert.Equal(new object?[] { 2, 1 }, children.Parameters.Select(parameter => parameter.Value).ToArray());
        Assert.Equal($"""
            SELECT "id", "description", "owner", "deletion_mark", "pieces", {Version}
            FROM "cat"."packages"
            WHERE "owner" = @p0 AND ("pieces" > @p1)
            ORDER BY "description", "id"
            LIMIT @p2
            OFFSET @p3
            """, owned.Text);
        Assert.Equal(new object?[] { Owner, 0, 2, 3 }, owned.Parameters.Select(parameter => parameter.Value).ToArray());
    }

    [Fact]
    public void The_hierarchy_is_paged_by_the_path_of_the_tree()
    {
        using var store = CreateStore();

        var statement = store.Sql.SelectInHierarchy<Nomenclature>(Parent, x => x.IsGroup, offset: 2, limit: 3);

        // The page is cut from the rows the traversal answers, in the order of the tree; the traversal is what it was.
        Assert.StartsWith(
            "WITH RECURSIVE \"tree\" AS (\n    SELECT " + NomenclatureColumns + ", " + Version + ", ARRAY[COALESCE(\"code\", ''), \"description\", \"id\"::text] AS \"path\"\n"
            + "    FROM \"cat\".\"nomenclature\"\n    WHERE \"parent\" = @p0\n",
            statement.Text);
        Assert.EndsWith("WHERE NOT \"visited\" AND \"is_group\"\nORDER BY \"path\"\nLIMIT @p1\nOFFSET @p2", statement.Text);
        Assert.Equal(new object?[] { Parent, 3, 2 }, statement.Parameters.Select(parameter => parameter.Value).ToArray());

        // From the root the parent is no parameter, and the page is the same.
        var whole = store.Sql.SelectInHierarchy<Job>(offset: 40, limit: 20);

        Assert.Contains("WHERE \"parent\" IS NULL\n", whole.Text);
        Assert.EndsWith("ORDER BY \"path\"\nLIMIT @p0\nOFFSET @p1", whole.Text);
        Assert.Equal(new object?[] { 20, 40 }, whole.Parameters.Select(parameter => parameter.Value).ToArray());
    }

    [Fact]
    public async Task A_negative_offset_or_limit_is_refused_before_the_database_is_touched()
    {
        using var store = CreateStore();
        // The connection is never opened: a reader that reached the database would fail another way.
        await using var session = new InfobaseSession(new NpgsqlConnection("Host=localhost"), store);

        var offset = await Assert.ThrowsAsync<ArgumentOutOfRangeException>(
            () => session.SelectAsync<Country>(offset: -1, cancellationToken: Ct));
        var limit = await Assert.ThrowsAsync<ArgumentOutOfRangeException>(
            () => session.SelectByParentAsync<Nomenclature>(Parent, x => x.IsGroup, limit: -1, cancellationToken: Ct));

        Assert.Equal("offset", offset.ParamName);
        Assert.Contains("The offset of a page cannot be negative.", offset.Message);
        Assert.Equal("limit", limit.ParamName);
        Assert.Contains("The limit of a page cannot be negative.", limit.Message);
    }

    [Fact]
    public async Task A_query_without_a_key_is_the_statement_of_the_select()
    {
        using var store = CreateStore();
        // The connection is never opened: a query that reached the database would fail another way.
        await using var session = new InfobaseSession(new NpgsqlConnection("Host=localhost"), store);

        var every = session.Query<Partner>().ToStatement();
        var byLead = session.Query<Partner>().Where(x => x.Lead == Owner).ToStatement();

        Assert.Equal(store.Sql.Select<Partner>().Text, every.Text);
        Assert.Empty(every.Parameters);
        Assert.Equal(store.Sql.Select<Partner>(x => x.Lead == Owner).Text, byLead.Text);
        Assert.Equal(new object?[] { Owner }, byLead.Parameters.Select(parameter => parameter.Value).ToArray());

        // With a page too: the order is that of the catalog, as the reader gives it.
        var statement = session.Query<Country>().Where(x => x.Description == "Belarus").Page(offset: 40, limit: 20).ToStatement();

        Assert.Equal(store.Sql.Select<Country>(x => x.Description == "Belarus", offset: 40, limit: 20).Text, statement.Text);
        Assert.Equal(new object?[] { "Belarus", 20, 40 }, statement.Parameters.Select(parameter => parameter.Value).ToArray());
    }

    [Fact]
    public async Task A_query_is_ordered_by_its_keys_and_the_id_ends_its_order()
    {
        using var store = CreateStore();
        // The connection is never opened: a query that reached the database would fail another way.
        await using var session = new InfobaseSession(new NpgsqlConnection("Host=localhost"), store);

        Assert.Equal($"""
            SELECT "id", "code", "description", "deletion_mark", "manager_id", {Version}
            FROM "cat"."partners"
            WHERE ("manager_id" = @p0)
            ORDER BY "manager_id" DESC, "description", "id"
            """, session.Query<Partner>().Where(x => x.Lead == Owner).OrderByDescending(x => x.Lead).ThenBy(x => x.Description).ToStatement().Text);

        // A key which is the id ends the order by itself.
        Assert.Contains("ORDER BY \"id\"", session.Query<Partner>().OrderBy(x => x.Id).ToStatement().Text);

        // A requisite of a value type is typed as an object in its key: the conversion names no column.
        Assert.Contains(
            "ORDER BY \"kind\", \"delivery\" DESC, \"id\"",
            session.Query<Offer>().OrderBy(x => x.Kind).ThenByDescending(x => x.Delivery).ToStatement().Text);
    }

    [Fact]
    public async Task The_conditions_of_a_query_are_joined_by_and()
    {
        using var store = CreateStore();
        // The connection is never opened: a query that reached the database would fail another way.
        await using var session = new InfobaseSession(new NpgsqlConnection("Host=localhost"), store);

        var statement = session.Query<Partner>()
            .Where(x => x.DeletionMark)
            .Where(x => x.Lead == Owner)
            .Where(x => x.Code == "A" || x.Code == "B")
            .ToStatement();

        // Each compound condition is parenthesized as a whole, so that an OR inside it does not reach past the AND.
        Assert.Equal($"""
            SELECT "id", "code", "description", "deletion_mark", "manager_id", {Version}
            FROM "cat"."partners"
            WHERE "deletion_mark" AND ("manager_id" = @p0) AND (("code" = @p1) OR ("code" = @p2))
            ORDER BY "code", "id"
            """, statement.Text);
        Assert.Equal(new object?[] { Owner, "A", "B" }, statement.Parameters.Select(parameter => parameter.Value).ToArray());

        // A null condition adds none, as in a reader.
        Assert.Equal(store.Sql.Select<Partner>().Text, session.Query<Partner>().Where(null).ToStatement().Text);
    }

    [Fact]
    public async Task A_page_of_a_query_is_cut_after_its_order()
    {
        using var store = CreateStore();
        // The connection is never opened: a query that reached the database would fail another way.
        await using var session = new InfobaseSession(new NpgsqlConnection("Host=localhost"), store);

        var statement = session.Query<Country>()
            .Where(x => !x.DeletionMark && x.Description!.Contains("Bel"))
            .OrderBy(x => x.Description)
            .Page(offset: 40, limit: 20)
            .ToStatement();

        Assert.Equal($"""
            SELECT "id", "description", "deletion_mark", {Version}
            FROM "cat"."countries"
            WHERE (NOT ("deletion_mark") AND ("description" LIKE @p0 ESCAPE '\'))
            ORDER BY "description", "id"
            LIMIT @p1
            OFFSET @p2
            """, statement.Text);

        // The parameters of the conditions come first, then those of the page: the limit before the offset.
        Assert.Equal(new object?[] { "%Bel%", 20, 40 }, statement.Parameters.Select(parameter => parameter.Value).ToArray());
    }

    [Fact]
    public void A_query_counts_the_elements_its_conditions_match_by_the_conditions_alone()
    {
        using var store = CreateStore();
        var partners = store.Model.GetCatalog<Partner>();
        Expression<Func<Partner, bool>> byLead = x => x.Lead == Owner;

        Assert.Equal(
            """
            SELECT count(*)
            FROM "cat"."partners"
            WHERE ("manager_id" = @p0)
            """,
            store.Sql.Count(partners, [byLead]).Text);
        Assert.Equal(
            """
            SELECT count(*)
            FROM "cat"."partners"
            """,
            store.Sql.Count(partners, []).Text);
    }

    [Fact]
    public void An_element_at_the_root_is_inserted_by_a_plain_insert()
    {
        using var store = CreateStore();
        var element = new Country { Id = Id, Description = "Belarus", DeletionMark = true };

        var statement = store.Sql.Insert(store.Model.GetCatalog<Country>(), element);

        Assert.Equal($"""
            INSERT INTO "cat"."countries" ("id", "description", "deletion_mark")
            VALUES
                (@p0, @p1, false)
            {Returning}
            """, statement.Text);
        // The mark is set by SetDeletionMarkAsync alone: an element is never inserted marked.
        Assert.Equal(new object?[] { Id, "Belarus" }, statement.Parameters.Select(parameter => parameter.Value).ToArray());
    }

    [Fact]
    public void The_enumeration_requisites_of_an_element_are_written_as_their_integers()
    {
        using var store = CreateStore();
        var element = new Offer { Id = Id, Code = "000000001", Description = "Repair", Kind = OfferKind.Work, Delivery = DeliveryWay.Courier };

        var statement = store.Sql.Insert(store.Model.GetCatalog<Offer>(), element);

        Assert.Equal($"""
            INSERT INTO "cat"."offers" ("id", "code", "description", "deletion_mark", "kind", "delivery")
            VALUES
                (@p0, @p1, @p2, false, @p3, @p4)
            {Returning}
            """, statement.Text);
        Assert.Equal(new object?[] { Id, "000000001", "Repair", 1, (short)1 }, statement.Parameters.Select(parameter => parameter.Value).ToArray());
    }

    [Fact]
    public void An_insert_under_a_parent_checks_the_parent_and_the_ancestors()
    {
        using var store = CreateStore();

        var statement = store.Sql.Insert(store.Model.GetCatalog<Nomenclature>(), Lens());

        Assert.Equal($"""
            {Above}
            INSERT INTO "cat"."nomenclature" ({NomenclatureColumns})
            SELECT @p0, @p1, @p2, @p3, @p4, false, @p5, @p6, @p7
            WHERE EXISTS (SELECT 1 FROM "cat"."nomenclature" WHERE "id" = @p3 AND "is_group")
              AND NOT EXISTS (SELECT 1 FROM "above" WHERE "id" = @p0)
            {Returning}
            """, statement.Text);
        Assert.Equal(
            new object?[] { Id, "00000000001", "Lens", Parent, false, "A-1", Owner, true },
            statement.Parameters.Select(parameter => parameter.Value).ToArray());
    }

    [Fact]
    public void An_insert_into_a_hierarchy_of_elements_checks_the_parent_without_the_kind()
    {
        using var store = CreateStore();
        var element = new Job { Id = Id, Code = "A", Parent = Parent };

        Assert.Equal($"""
            WITH RECURSIVE "above" AS (
                SELECT "id", "parent" FROM "cat"."jobs" WHERE "id" = @p3
                UNION ALL
                SELECT "element"."id", "element"."parent" FROM "cat"."jobs" "element"
                    JOIN "above" ON "element"."id" = "above"."parent"
            ) CYCLE "id" SET "visited" TO true DEFAULT false USING "trail"
            INSERT INTO "cat"."jobs" ("id", "code", "description", "parent", "deletion_mark", "due")
            SELECT @p0, @p1, @p2, @p3, false, @p4
            WHERE EXISTS (SELECT 1 FROM "cat"."jobs" WHERE "id" = @p3)
              AND NOT EXISTS (SELECT 1 FROM "above" WHERE "id" = @p0)
            {Returning}
            """, store.Sql.Insert(store.Model.GetCatalog<Job>(), element).Text);
    }

    [Fact]
    public void An_insert_into_an_owned_catalog_checks_the_owner()
    {
        using var store = CreateStore();
        var element = new Unit { Id = Id, Code = "00001", Description = "pcs", Owner = Owner, Factor = 1m };

        var statement = store.Sql.Insert(store.Model.GetCatalog<Unit>(), element);

        Assert.Equal($"""
            INSERT INTO "cat"."units" ("id", "code", "description", "owner", "deletion_mark", "factor")
            SELECT @p0, @p1, @p2, @p3, false, @p4
            WHERE EXISTS (SELECT 1 FROM "cat"."nomenclature" WHERE "id" = @p3)
            {Returning}
            """, statement.Text);
    }

    [Fact]
    public void An_update_leaves_the_kind_and_the_mark_alone_and_checks_what_an_insert_checks()
    {
        using var store = CreateStore();
        var element = Lens();
        element.IsGroup = true;

        var statement = store.Sql.Update(store.Model.GetCatalog<Nomenclature>(), element);

        Assert.Equal($"""
            {Above.Replace("@p3", "@p2")}
            UPDATE "cat"."nomenclature" AS "stored"
            SET "code" = @p0, "description" = @p1, "parent" = @p2, "article" = @p3, "default_unit" = @p4, "service" = @p5
            WHERE "stored"."id" = @p6
              AND ("stored"."xmin"::text)::bigint = @p7
              AND "stored"."is_group" = @p8
              AND EXISTS (SELECT 1 FROM "cat"."nomenclature" WHERE "id" = @p2 AND "is_group")
              AND NOT EXISTS (SELECT 1 FROM "above" WHERE "id" = @p6)
            {Returning}
            """, statement.Text);
        Assert.Equal(
            new object?[] { "00000000001", "Lens", Parent, "A-1", Owner, true, Id, Read, true },
            statement.Parameters.Select(parameter => parameter.Value).ToArray());
    }

    [Fact]
    public void An_update_of_an_owned_element_checks_the_owner_and_one_of_a_flat_catalog_sets_the_description_alone()
    {
        using var store = CreateStore();

        Assert.Equal($"""
            UPDATE "cat"."units" AS "stored"
            SET "code" = @p0, "description" = @p1, "owner" = @p2, "factor" = @p3
            WHERE "stored"."id" = @p4
              AND ("stored"."xmin"::text)::bigint = @p5
              AND EXISTS (SELECT 1 FROM "cat"."nomenclature" WHERE "id" = @p2)
            {Returning}
            """, store.Sql.Update(store.Model.GetCatalog<Unit>(), new Unit { Id = Id, Code = "1", Owner = Owner, Version = Read }).Text);
        Assert.Equal($"""
            UPDATE "cat"."countries" AS "stored"
            SET "description" = @p0
            WHERE "stored"."id" = @p1
              AND ("stored"."xmin"::text)::bigint = @p2
            {Returning}
            """, store.Sql.Update(store.Model.GetCatalog<Country>(), new Country { Id = Id, Version = Read }).Text);
    }

    [Fact]
    public void A_group_is_written_with_no_code_as_null()
    {
        using var store = CreateStore();
        var group = new Nomenclature { Id = Id, Description = "Lenses", IsGroup = true, Version = Read };

        var inserted = store.Sql.Insert(store.Model.GetCatalog<Nomenclature>(), group);
        var updated = store.Sql.Update(store.Model.GetCatalog<Nomenclature>(), group);

        Assert.Equal($"""
            INSERT INTO "cat"."nomenclature" ({NomenclatureColumns})
            VALUES
                (@p0, @p1, @p2, @p3, @p4, false, @p5, @p6, @p7)
            {Returning}
            """, inserted.Text);
        // A NULL goes to PostgreSQL as DBNull: the code of the group, its parent at the root, and a requisite left empty.
        Assert.Equal(
            new object?[] { Id, DBNull.Value, "Lenses", DBNull.Value, true, DBNull.Value, Guid.Empty, false },
            inserted.Parameters.Select(parameter => parameter.Value).ToArray());
        Assert.StartsWith(
            "UPDATE \"cat\".\"nomenclature\" AS \"stored\"\nSET \"code\" = @p0, \"description\" = @p1, \"parent\" = @p2,",
            updated.Text);
        Assert.Equal(DBNull.Value, updated.Parameters[0].Value);
    }

    [Fact]
    public void A_catalog_with_nothing_to_change_cannot_be_updated()
    {
        using var store = new InfobaseStore(options => options
            .WithConnectionString("Host=localhost")
            .Catalog<Bare>());

        Assert.Contains("has nothing to update",
            Assert.Throws<NotSupportedException>(() => store.Sql.Update(store.Model.GetCatalog<Bare>(), new Bare { Id = Id })).Message);
    }

    [Fact]
    public void A_group_with_children_is_not_deleted_and_a_flat_catalog_deletes_by_the_id_alone()
    {
        using var store = CreateStore();

        Assert.Equal("""
            DELETE FROM "cat"."nomenclature" WHERE "id" = @p0
                AND NOT EXISTS (SELECT 1 FROM "cat"."nomenclature" "child" WHERE "child"."parent" = @p0)
            """, store.Sql.Delete(store.Model.GetCatalog<Nomenclature>(), Id).Text);
        Assert.Equal("DELETE FROM \"cat\".\"countries\" WHERE \"id\" = @p0", store.Sql.Delete(store.Model.GetCatalog<Country>(), Id).Text);
    }

    [Fact]
    public void A_delete_and_a_mark_check_the_version_when_one_is_given()
    {
        using var store = CreateStore();

        var mark = store.Sql.SetDeletionMark(store.Model.GetCatalog<Partner>(), Id, mark: true, version: Read);

        Assert.Equal("""
            DELETE FROM "cat"."nomenclature" WHERE "id" = @p0 AND ("xmin"::text)::bigint = @p1
                AND NOT EXISTS (SELECT 1 FROM "cat"."nomenclature" "child" WHERE "child"."parent" = @p0)
            """, store.Sql.Delete(store.Model.GetCatalog<Nomenclature>(), Id, Read).Text);
        Assert.Equal("""
            UPDATE "cat"."partners" SET "deletion_mark" = @p2
            WHERE "id" IN (
                SELECT "id" FROM "cat"."partners" WHERE "id" = @p0 AND ("xmin"::text)::bigint = @p1
            )
            """, mark[0].Text);
        Assert.Equal(new object?[] { Id, Read, true }, mark[0].Parameters.Select(parameter => parameter.Value).ToArray());
    }

    [Fact]
    public void A_deleted_owner_takes_the_elements_of_every_catalog_under_it_three_levels_down()
    {
        using var store = CreateStore();

        var statements = store.Sql.DeleteOwned(store.Model.GetCatalog<Nomenclature>(), Id);

        Assert.Equal(
        [
            """
            DELETE FROM "cat"."labels" WHERE "owner" IN (
                SELECT "id" FROM "cat"."packages" WHERE "owner" IN (
                    SELECT "id" FROM "cat"."units" WHERE "owner" = @p0
                )
            )
            """,
            """
            DELETE FROM "cat"."packages" WHERE "owner" IN (
                SELECT "id" FROM "cat"."units" WHERE "owner" = @p0
            )
            """,
            """
            DELETE FROM "cat"."units" WHERE "owner" = @p0
            """,
        ], statements.Select(statement => statement.Text).ToArray());
    }

    [Fact]
    public void A_deleted_partner_takes_its_contracts_a_catalog_that_is_owned_and_hierarchical()
    {
        using var store = CreateStore();

        Assert.Equal(
            """
            DELETE FROM "cat"."contracts" WHERE "owner" = @p0
            """,
            Assert.Single(store.Sql.DeleteOwned(store.Model.GetCatalog<Partner>(), Id)).Text);
    }

    [Fact]
    public void A_mark_reaches_what_is_under_an_element_in_a_hierarchy()
    {
        using var store = CreateStore();

        Assert.Equal("""
            WITH RECURSIVE "tree" AS (
                SELECT "id" FROM "cat"."nomenclature" WHERE "id" = @p0
                UNION ALL
                SELECT "element"."id" FROM "cat"."nomenclature" "element" JOIN "tree" ON "element"."parent" = "tree"."id"
            ) CYCLE "id" SET "visited" TO true DEFAULT false USING "trail"
            UPDATE "cat"."nomenclature" SET "deletion_mark" = @p1
            WHERE "id" IN (SELECT "id" FROM "tree" WHERE NOT "visited")
            """, store.Sql.SetDeletionMark(store.Model.GetCatalog<Nomenclature>(), Id, mark: true)[0].Text);
    }

    [Fact]
    public void A_mark_reaches_the_elements_of_the_owned_catalogs_three_levels_down()
    {
        using var store = CreateStore();

        var statements = store.Sql.SetDeletionMark(store.Model.GetCatalog<Nomenclature>(), Id, mark: false);

        Assert.Equal(
        [
            """
            UPDATE "cat"."labels" SET "deletion_mark" = @p1
            WHERE "id" IN (
                SELECT "id" FROM "cat"."labels" WHERE "owner" IN (
                    SELECT "id" FROM "cat"."packages" WHERE "owner" IN (
                        SELECT "id" FROM "cat"."units" WHERE "owner" IN (
                            WITH RECURSIVE "owners" AS (
                                SELECT "id" FROM "cat"."nomenclature" WHERE "id" = @p0
                                UNION ALL
                                SELECT "element"."id" FROM "cat"."nomenclature" "element" JOIN "owners" ON "element"."parent" = "owners"."id"
                            ) CYCLE "id" SET "visited" TO true DEFAULT false USING "trail"
                            SELECT "id" FROM "owners" WHERE NOT "visited"
                        )
                    )
                )
            )
            """,
            """
            UPDATE "cat"."packages" SET "deletion_mark" = @p1
            WHERE "id" IN (
                SELECT "id" FROM "cat"."packages" WHERE "owner" IN (
                    SELECT "id" FROM "cat"."units" WHERE "owner" IN (
                        WITH RECURSIVE "owners" AS (
                            SELECT "id" FROM "cat"."nomenclature" WHERE "id" = @p0
                            UNION ALL
                            SELECT "element"."id" FROM "cat"."nomenclature" "element" JOIN "owners" ON "element"."parent" = "owners"."id"
                        ) CYCLE "id" SET "visited" TO true DEFAULT false USING "trail"
                        SELECT "id" FROM "owners" WHERE NOT "visited"
                    )
                )
            )
            """,
            """
            UPDATE "cat"."units" SET "deletion_mark" = @p1
            WHERE "id" IN (
                SELECT "id" FROM "cat"."units" WHERE "owner" IN (
                    WITH RECURSIVE "owners" AS (
                        SELECT "id" FROM "cat"."nomenclature" WHERE "id" = @p0
                        UNION ALL
                        SELECT "element"."id" FROM "cat"."nomenclature" "element" JOIN "owners" ON "element"."parent" = "owners"."id"
                    ) CYCLE "id" SET "visited" TO true DEFAULT false USING "trail"
                    SELECT "id" FROM "owners" WHERE NOT "visited"
                )
            )
            """,
        ], statements.Skip(1).Select(statement => statement.Text).ToArray());
    }

    [Fact]
    public void The_mark_of_an_owned_element_starts_from_the_element_alone_as_the_catalog_is_flat()
    {
        using var store = CreateStore();

        var statements = store.Sql.SetDeletionMark(store.Model.GetCatalog<Unit>(), Id, mark: true);

        Assert.Equal(
        [
            """
            UPDATE "cat"."units" SET "deletion_mark" = @p1
            WHERE "id" IN (
                SELECT "id" FROM "cat"."units" WHERE "id" = @p0
            )
            """,
            """
            UPDATE "cat"."labels" SET "deletion_mark" = @p1
            WHERE "id" IN (
                SELECT "id" FROM "cat"."labels" WHERE "owner" IN (
                    SELECT "id" FROM "cat"."packages" WHERE "owner" = @p0
                )
            )
            """,
            """
            UPDATE "cat"."packages" SET "deletion_mark" = @p1
            WHERE "id" IN (
                SELECT "id" FROM "cat"."packages" WHERE "owner" = @p0
            )
            """,
        ], statements.Select(statement => statement.Text).ToArray());
    }

    [Fact]
    public void The_reasons_of_a_refused_write_and_of_a_refused_delete_are_read_back()
    {
        using var store = CreateStore();
        var element = new Unit { Id = Id, Owner = Owner };

        Assert.Equal(
            "SELECT EXISTS (SELECT 1 FROM \"cat\".\"units\" WHERE \"id\" = @p0) AS \"stored\", "
            + "EXISTS (SELECT 1 FROM \"cat\".\"units\" WHERE \"id\" = @p0 AND (\"xmin\"::text)::bigint = @p1) AS \"unchanged\", "
            + "EXISTS (SELECT 1 FROM \"cat\".\"nomenclature\" WHERE \"id\" = @p2) AS \"owner_exists\"",
            store.Sql.Refusals(store.Model.GetCatalog<Unit>(), element).Text);
        Assert.Equal(
            "SELECT EXISTS (SELECT 1 FROM \"cat\".\"nomenclature\" WHERE \"id\" = @p0) AS \"stored\", "
            + "EXISTS (SELECT 1 FROM \"cat\".\"nomenclature\" \"child\" WHERE \"child\".\"parent\" = @p0) AS \"has_children\"",
            store.Sql.RowRefusals(store.Model.GetCatalog<Nomenclature>(), Id).Text);
    }

    [Fact]
    public void The_reasons_of_a_refused_delete_or_mark_name_the_version_when_one_is_given()
    {
        using var store = CreateStore();

        Assert.Equal(
            "SELECT EXISTS (SELECT 1 FROM \"cat\".\"countries\" WHERE \"id\" = @p0) AS \"stored\", "
            + "EXISTS (SELECT 1 FROM \"cat\".\"countries\" WHERE \"id\" = @p0 AND (\"xmin\"::text)::bigint = @p1) AS \"unchanged\"",
            store.Sql.RowRefusals(store.Model.GetCatalog<Country>(), Id, Read).Text);
    }

    [Fact]
    public void The_refusals_of_a_write_under_a_parent_name_the_version_the_parent_its_kind_and_the_ancestors()
    {
        using var store = CreateStore();

        var statement = store.Sql.Refusals(store.Model.GetCatalog<Nomenclature>(), Lens());

        Assert.Contains(
            "SELECT EXISTS (SELECT 1 FROM \"cat\".\"nomenclature\" WHERE \"id\" = @p0) AS \"stored\", "
            + "EXISTS (SELECT 1 FROM \"cat\".\"nomenclature\" WHERE \"id\" = @p0 AND (\"xmin\"::text)::bigint = @p1) AS \"unchanged\", "
            + "COALESCE((SELECT \"is_group\" FROM \"cat\".\"nomenclature\" WHERE \"id\" = @p0), false) AS \"stored_is_group\", "
            + "EXISTS (SELECT 1 FROM \"cat\".\"nomenclature\" WHERE \"id\" = @p2) AS \"parent_exists\"",
            statement.Text);
        Assert.Contains("AS \"parent_is_group\"", statement.Text);
        Assert.Contains("EXISTS (WITH RECURSIVE \"above\" AS (", statement.Text);
        Assert.Contains("SELECT 1 FROM \"above\" WHERE \"id\" = @p0) AS \"cycle\"", statement.Text);
    }

    [Fact]
    public void An_insert_into_a_catalog_that_is_hierarchical_and_owned_checks_that_the_parent_has_the_owner_of_the_element()
    {
        using var store = CreateStore();
        var element = new Contract { Id = Id, Code = "C-00001", Description = "Supply", Parent = Parent, Owner = Owner, Signed = new DateOnly(2026, 1, 2) };

        var statement = store.Sql.Insert(store.Model.GetCatalog<Contract>(), element);

        Assert.Equal("""
            WITH RECURSIVE "above" AS (
                SELECT "id", "parent" FROM "cat"."contracts" WHERE "id" = @p3
                UNION ALL
                SELECT "element"."id", "element"."parent" FROM "cat"."contracts" "element"
                    JOIN "above" ON "element"."id" = "above"."parent"
            ) CYCLE "id" SET "visited" TO true DEFAULT false USING "trail"
            INSERT INTO "cat"."contracts" ("id", "code", "description", "parent", "is_group", "owner", "deletion_mark", "signed")
            SELECT @p0, @p1, @p2, @p3, @p4, @p5, false, @p6
            WHERE EXISTS (SELECT 1 FROM "cat"."contracts" WHERE "id" = @p3 AND "is_group" AND "owner" = @p5)
              AND NOT EXISTS (SELECT 1 FROM "above" WHERE "id" = @p0)
              AND EXISTS (SELECT 1 FROM "cat"."partners" WHERE "id" = @p5)
            RETURNING ("xmin"::text)::bigint
            """, statement.Text);
        Assert.Equal(
            new object?[] { Id, "C-00001", "Supply", Parent, false, Owner, new DateOnly(2026, 1, 2) },
            statement.Parameters.Select(parameter => parameter.Value).ToArray());
    }

    [Fact]
    public void An_update_of_an_element_with_a_parent_and_an_owner_checks_the_version_the_parent_the_owner_and_what_is_under()
    {
        using var store = CreateStore();
        var element = new Contract { Id = Id, Code = "C-00001", Parent = Parent, Owner = Owner, Version = Read };

        var statement = store.Sql.Update(store.Model.GetCatalog<Contract>(), element);

        // What is under the element keeps its owner: the owner of the element does not change under elements of another owner.
        Assert.Equal($"""
            WITH RECURSIVE "above" AS (
                SELECT "id", "parent" FROM "cat"."contracts" WHERE "id" = @p2
                UNION ALL
                SELECT "element"."id", "element"."parent" FROM "cat"."contracts" "element"
                    JOIN "above" ON "element"."id" = "above"."parent"
            ) CYCLE "id" SET "visited" TO true DEFAULT false USING "trail"
            UPDATE "cat"."contracts" AS "stored"
            SET "code" = @p0, "description" = @p1, "parent" = @p2, "owner" = @p3, "signed" = @p4
            WHERE "stored"."id" = @p5
              AND ("stored"."xmin"::text)::bigint = @p6
              AND "stored"."is_group" = @p7
              AND EXISTS (SELECT 1 FROM "cat"."contracts" WHERE "id" = @p2 AND "is_group" AND "owner" = @p3)
              AND NOT EXISTS (SELECT 1 FROM "above" WHERE "id" = @p5)
              AND EXISTS (SELECT 1 FROM "cat"."partners" WHERE "id" = @p3)
              AND NOT EXISTS (SELECT 1 FROM "cat"."contracts" WHERE "parent" = @p5 AND "owner" IS DISTINCT FROM @p3)
            {Returning}
            """, statement.Text);
    }

    [Fact]
    public void The_refusals_of_a_write_into_a_catalog_that_is_hierarchical_and_owned_name_every_check()
    {
        using var store = CreateStore();
        var element = new Contract { Id = Id, Parent = Parent, Owner = Owner };

        var statement = store.Sql.Refusals(store.Model.GetCatalog<Contract>(), element);

        Assert.StartsWith(
            "SELECT EXISTS (SELECT 1 FROM \"cat\".\"contracts\" WHERE \"id\" = @p0) AS \"stored\", "
            + "EXISTS (SELECT 1 FROM \"cat\".\"contracts\" WHERE \"id\" = @p0 AND (\"xmin\"::text)::bigint = @p1) AS \"unchanged\", "
            + "COALESCE((SELECT \"is_group\" FROM \"cat\".\"contracts\" WHERE \"id\" = @p0), false) AS \"stored_is_group\", "
            + "EXISTS (SELECT 1 FROM \"cat\".\"contracts\" WHERE \"id\" = @p2) AS \"parent_exists\", "
            + "COALESCE((SELECT \"is_group\" FROM \"cat\".\"contracts\" WHERE \"id\" = @p2), false) AS \"parent_is_group\", "
            + "EXISTS (SELECT 1 FROM \"cat\".\"contracts\" WHERE \"id\" = @p2 AND \"owner\" = @p3) AS \"parent_owner\", "
            + "EXISTS (WITH RECURSIVE \"above\" AS (",
            statement.Text);
        Assert.EndsWith(
            "SELECT 1 FROM \"above\" WHERE \"id\" = @p0) AS \"cycle\", "
            + "EXISTS (SELECT 1 FROM \"cat\".\"partners\" WHERE \"id\" = @p3) AS \"owner_exists\", "
            + "EXISTS (SELECT 1 FROM \"cat\".\"contracts\" WHERE \"parent\" = @p0 AND \"owner\" IS DISTINCT FROM @p3) AS \"children_of_another_owner\"",
            statement.Text);
    }

    [Fact]
    public void A_mark_reaches_a_catalog_that_is_owned_and_hierarchical_with_what_is_under_its_elements()
    {
        using var store = CreateStore();

        var statements = store.Sql.SetDeletionMark(store.Model.GetCatalog<Partner>(), Id, mark: true);

        Assert.Equal(
        [
            """
            UPDATE "cat"."partners" SET "deletion_mark" = @p1
            WHERE "id" IN (
                SELECT "id" FROM "cat"."partners" WHERE "id" = @p0
            )
            """,
            """
            WITH RECURSIVE "tree" AS (
                SELECT "id" FROM "cat"."contracts" WHERE "owner" = @p0
                UNION ALL
                SELECT "element"."id" FROM "cat"."contracts" "element" JOIN "tree" ON "element"."parent" = "tree"."id"
            ) CYCLE "id" SET "visited" TO true DEFAULT false USING "trail"
            UPDATE "cat"."contracts" SET "deletion_mark" = @p1
            WHERE "id" IN (SELECT "id" FROM "tree" WHERE NOT "visited")
            """,
        ], statements.Select(statement => statement.Text).ToArray());
    }

    [Fact]
    public void A_group_at_the_root_of_a_hierarchical_catalog_is_inserted_by_a_plain_insert()
    {
        using var store = CreateStore();
        var element = new Nomenclature { Id = Id, Code = "00000000001", Description = "Lenses", IsGroup = true };

        var statement = store.Sql.Insert(store.Model.GetCatalog<Nomenclature>(), element);

        Assert.Equal($"""
            INSERT INTO "cat"."nomenclature" ({NomenclatureColumns})
            VALUES
                (@p0, @p1, @p2, @p3, @p4, false, @p5, @p6, @p7)
            {Returning}
            """, statement.Text);
        // A NULL goes to PostgreSQL as DBNull: the parent of a group at the root, and a requisite left empty.
        Assert.Equal(
            new object?[] { Id, "00000000001", "Lenses", DBNull.Value, true, DBNull.Value, Guid.Empty, false },
            statement.Parameters.Select(parameter => parameter.Value).ToArray());
    }

    [Fact]
    public void An_update_in_a_hierarchy_of_elements_checks_the_parent_and_never_the_kind()
    {
        using var store = CreateStore();

        Assert.Equal($"""
            WITH RECURSIVE "above" AS (
                SELECT "id", "parent" FROM "cat"."jobs" WHERE "id" = @p2
                UNION ALL
                SELECT "element"."id", "element"."parent" FROM "cat"."jobs" "element"
                    JOIN "above" ON "element"."id" = "above"."parent"
            ) CYCLE "id" SET "visited" TO true DEFAULT false USING "trail"
            UPDATE "cat"."jobs" AS "stored"
            SET "code" = @p0, "description" = @p1, "parent" = @p2, "due" = @p3
            WHERE "stored"."id" = @p4
              AND ("stored"."xmin"::text)::bigint = @p5
              AND EXISTS (SELECT 1 FROM "cat"."jobs" WHERE "id" = @p2)
              AND NOT EXISTS (SELECT 1 FROM "above" WHERE "id" = @p4)
            {Returning}
            """, store.Sql.Update(store.Model.GetCatalog<Job>(), new Job { Id = Id, Code = "A", Parent = Parent, Version = Read }).Text);
        Assert.Equal($"""
            UPDATE "cat"."jobs" AS "stored"
            SET "code" = @p0, "description" = @p1, "parent" = @p2, "due" = @p3
            WHERE "stored"."id" = @p4
              AND ("stored"."xmin"::text)::bigint = @p5
            {Returning}
            """, store.Sql.Update(store.Model.GetCatalog<Job>(), new Job { Id = Id, Code = "A", Version = Read }).Text);
    }

    [Fact]
    public void A_catalog_with_the_series_none_gets_no_unique_index_and_is_still_searched_by_code()
    {
        using var store = new InfobaseStore(options => options
            .WithConnectionString("Host=localhost")
            .Catalog<Loose>());

        Assert.Equal(CodeSeries.None, store.Model.GetCatalog<Loose>().CodeSeries);
        Assert.Contains("\"code\" varchar(4)", store.Sql.CreateScript());
        Assert.DoesNotContain("ux_loose_code", store.Sql.CreateScript());
        Assert.Equal($"""
            SELECT "id", "code", "description", "deletion_mark", {Version}
            FROM "cat"."loose"
            WHERE "code" = @p0
            ORDER BY "code", "id"
            LIMIT 1
            """, store.Sql.FindByCode<Loose>("A").Text);
    }

    [Fact]
    public void A_set_of_elements_is_inserted_by_one_statement_from_an_array_per_column()
    {
        using var store = CreateStore();
        var elements = new[] { new Country { Id = Id, Description = "Belarus" }, new Country { Id = Other } };

        var statement = store.Sql.InsertMany(store.Model.GetCatalog<Country>(), elements);

        Assert.Equal($"""
            WITH "set" AS (
                SELECT * FROM unnest(@p0, @p1) AS "source" ("id", "description")
            ),
            "checked" AS (
                SELECT "id", "description", (NOT EXISTS (SELECT 1 FROM "cat"."countries" "stored" WHERE "stored"."id" = "set"."id")) AS "ok"
                FROM "set"
            )
            INSERT INTO "cat"."countries" ("id", "description", "deletion_mark")
            SELECT "id", "description", false
            FROM "checked"
            WHERE (SELECT bool_and("ok") FROM "checked")
            RETURNING "id", ("xmin"::text)::bigint
            """, statement.Text);
        Assert.Equal(new[] { Id, Other }, (Guid[]?)statement.Parameters[0].Value);
        Assert.Equal(new[] { "Belarus", null }, (string?[]?)statement.Parameters[1].Value);
    }

    [Fact]
    public void A_set_under_parents_is_checked_for_every_parent_and_for_a_stored_id_or_code()
    {
        using var store = CreateStore();
        var group = new Nomenclature { Id = Other, Code = "00000000002", Description = "Lenses", IsGroup = true };

        var statement = store.Sql.InsertMany(store.Model.GetCatalog<Nomenclature>(), [Lens(), group]);

        // A group may have no code: a row without one stays out of the check of the code, as it stays out of the index.
        Assert.Equal($"""
            WITH "set" AS (
                SELECT * FROM unnest(@p0, @p1, @p2, @p3, @p4, @p5, @p6, @p7) AS "source" ("id", "code", "description", "parent", "is_group", "article", "default_unit", "service")
            ),
            "checked" AS (
                SELECT "id", "code", "description", "parent", "is_group", "article", "default_unit", "service", (
                    NOT EXISTS (SELECT 1 FROM "cat"."nomenclature" "stored" WHERE "stored"."id" = "set"."id")
                    AND NOT EXISTS (SELECT 1 FROM "cat"."nomenclature" "stored" WHERE "stored"."code" IS NOT DISTINCT FROM "set"."code" AND "set"."code" IS NOT NULL)
                    AND ("set"."parent" IS NULL OR EXISTS (SELECT 1 FROM "cat"."nomenclature" WHERE "id" = "set"."parent" AND "is_group"))
                ) AS "ok"
                FROM "set"
            )
            INSERT INTO "cat"."nomenclature" ({NomenclatureColumns})
            SELECT "id", "code", "description", "parent", "is_group", false, "article", "default_unit", "service"
            FROM "checked"
            WHERE (SELECT bool_and("ok") FROM "checked")
            RETURNING "id", ("xmin"::text)::bigint
            """, statement.Text);
        Assert.Equal(new[] { Id, Other }, (Guid[]?)statement.Parameters[0].Value);
        Assert.Equal(new[] { "00000000001", "00000000002" }, (string[]?)statement.Parameters[1].Value);
        Assert.Equal(new Guid?[] { Parent, null }, (Guid?[]?)statement.Parameters[3].Value);
        Assert.Equal(new[] { false, true }, (bool[]?)statement.Parameters[4].Value);
    }

    [Fact]
    public void A_set_of_an_owned_catalog_is_checked_for_every_owner_and_for_a_code_within_the_owner()
    {
        using var store = CreateStore();
        var units = new[]
        {
            new Unit { Id = Id, Code = "00001", Description = "pcs", Owner = Owner, Factor = 1m },
            new Unit { Id = Other, Code = "00001", Description = "box", Owner = Guid.Empty, Factor = 12m },
        };

        var statement = store.Sql.InsertMany(store.Model.GetCatalog<Unit>(), units);

        Assert.Equal($"""
            WITH "set" AS (
                SELECT * FROM unnest(@p0, @p1, @p2, @p3, @p4) AS "source" ("id", "code", "description", "owner", "factor")
            ),
            "checked" AS (
                SELECT "id", "code", "description", "owner", "factor", (
                    NOT EXISTS (SELECT 1 FROM "cat"."units" "stored" WHERE "stored"."id" = "set"."id")
                    AND NOT EXISTS (SELECT 1 FROM "cat"."units" "stored" WHERE "stored"."owner" IS NOT DISTINCT FROM "set"."owner" AND "stored"."code" IS NOT DISTINCT FROM "set"."code")
                    AND EXISTS (SELECT 1 FROM "cat"."nomenclature" WHERE "id" = "set"."owner")
                ) AS "ok"
                FROM "set"
            )
            INSERT INTO "cat"."units" ("id", "code", "description", "owner", "deletion_mark", "factor")
            SELECT "id", "code", "description", "owner", false, "factor"
            FROM "checked"
            WHERE (SELECT bool_and("ok") FROM "checked")
            RETURNING "id", ("xmin"::text)::bigint
            """, statement.Text);
        Assert.Equal(new[] { 1m, 12m }, (decimal[]?)statement.Parameters[4].Value);
    }

    [Fact]
    public void A_set_is_updated_by_one_statement_and_checked_against_the_tree_as_the_set_would_leave_it()
    {
        using var store = CreateStore();
        var group = new Nomenclature { Id = Other, Code = "00000000002", Description = "Lenses", IsGroup = true, Version = Read };

        var statement = store.Sql.UpdateMany(store.Model.GetCatalog<Nomenclature>(), [Lens(), group]);

        // "written" is an element of the set: the parent it gives is the one the walk follows, a null at the root included.
        Assert.Equal($"""
            WITH RECURSIVE "set" AS (
                SELECT * FROM unnest(@p0, @p1, @p2, @p3, @p4, @p5, @p6, @p7, @p8) AS "source" ("id", "code", "description", "parent", "article", "default_unit", "service", "is_group", "version")
            ),
            "above" AS (
                SELECT "set"."id", "element"."id" AS "ancestor", CASE WHEN "written"."id" IS NULL THEN "element"."parent" ELSE "written"."parent" END AS "parent"
                FROM "set"
                    JOIN "cat"."nomenclature" "element" ON "element"."id" = "set"."parent"
                    LEFT JOIN "set" "written" ON "written"."id" = "element"."id"
                UNION ALL
                SELECT "above"."id", "element"."id", CASE WHEN "written"."id" IS NULL THEN "element"."parent" ELSE "written"."parent" END
                FROM "above"
                    JOIN "cat"."nomenclature" "element" ON "element"."id" = "above"."parent"
                    LEFT JOIN "set" "written" ON "written"."id" = "element"."id"
            ) CYCLE "id", "ancestor" SET "visited" TO true DEFAULT false USING "trail",
            "checked" AS (
                SELECT "id", "code", "description", "parent", "article", "default_unit", "service", "is_group", "version", (
                    EXISTS (SELECT 1 FROM "cat"."nomenclature" "stored" WHERE "stored"."id" = "set"."id" AND ("stored"."xmin"::text)::bigint = "set"."version")
                    AND EXISTS (SELECT 1 FROM "cat"."nomenclature" "stored" WHERE "stored"."id" = "set"."id" AND "stored"."is_group" = "set"."is_group")
                    AND ("set"."parent" IS NULL OR EXISTS (SELECT 1 FROM "cat"."nomenclature" WHERE "id" = "set"."parent" AND "is_group"))
                    AND NOT EXISTS (SELECT 1 FROM "above" WHERE "id" = "set"."id" AND "ancestor" = "set"."id")
                    AND NOT EXISTS (SELECT 1 FROM "cat"."nomenclature" "stored" WHERE "stored"."code" IS NOT DISTINCT FROM "set"."code" AND "stored"."id" <> "set"."id" AND "set"."code" IS NOT NULL)
                ) AS "ok"
                FROM "set"
            )
            UPDATE "cat"."nomenclature" AS "stored"
            SET "code" = "checked"."code", "description" = "checked"."description", "parent" = "checked"."parent", "article" = "checked"."article", "default_unit" = "checked"."default_unit", "service" = "checked"."service"
            FROM "checked"
            WHERE "stored"."id" = "checked"."id"
              AND (SELECT bool_and("ok") FROM "checked")
            RETURNING "stored"."id", ("stored"."xmin"::text)::bigint
            """, statement.Text);
        Assert.Equal(new[] { Read, Read }, (long[]?)statement.Parameters[8].Value);
    }

    [Fact]
    public void A_catalog_with_nothing_to_change_cannot_be_updated_by_a_set()
    {
        using var store = new InfobaseStore(options => options
            .WithConnectionString("Host=localhost")
            .Catalog<Bare>());

        Assert.Contains("has nothing to update",
            Assert.Throws<NotSupportedException>(() => store.Sql.UpdateMany(store.Model.GetCatalog<Bare>(), [new Bare { Id = Id }])).Message);
    }

    [Fact]
    public void A_set_is_deleted_by_one_statement_as_a_whole()
    {
        using var store = CreateStore();

        Assert.Equal("""
            WITH "set" AS (
                SELECT * FROM unnest(@p0, @p1) AS "source" ("id", "version")
            ),
            "checked" AS (
                SELECT "id", "version", (
                    EXISTS (SELECT 1 FROM "cat"."nomenclature" WHERE "id" = "set"."id")
                    AND ("set"."version" = 0 OR EXISTS (SELECT 1 FROM "cat"."nomenclature" WHERE "id" = "set"."id" AND ("xmin"::text)::bigint = "set"."version"))
                    AND NOT EXISTS (SELECT 1 FROM "cat"."nomenclature" "child" WHERE "child"."parent" = "set"."id")
                ) AS "ok"
                FROM "set"
            ),
            "deleted" AS (
                DELETE FROM "cat"."nomenclature"
                WHERE "id" IN (SELECT "id" FROM "checked")
                  AND (SELECT bool_and("ok") FROM "checked")
                RETURNING "id"
            )
            SELECT "id" FROM "deleted"
            """, store.Sql.DeleteMany(store.Model.GetCatalog<Nomenclature>(), [(Id, 0L), (Other, Read)]).Text);
        Assert.Equal("DELETE FROM \"cat\".\"countries\" WHERE \"id\" = @p0", store.Sql.Delete(store.Model.GetCatalog<Country>(), Id).Text);
    }

    [Fact]
    public void A_deleted_set_takes_the_elements_of_every_catalog_under_it_for_every_id()
    {
        using var store = CreateStore();

        // The column of the unnest is named "id" itself: unnamed, "id" would be read from the table the delete stands on, and nothing would go.
        Assert.Equal(
            [
                """
                DELETE FROM "cat"."labels" WHERE "owner" IN (
                    SELECT "id" FROM "cat"."packages" WHERE "owner" IN (
                        SELECT "id" FROM "cat"."units" WHERE "owner" IN (
                            SELECT "id" FROM unnest(@p0) AS "source" ("id")
                        )
                    )
                )
                """,
                """
                DELETE FROM "cat"."packages" WHERE "owner" IN (
                    SELECT "id" FROM "cat"."units" WHERE "owner" IN (
                        SELECT "id" FROM unnest(@p0) AS "source" ("id")
                    )
                )
                """,
                """
                DELETE FROM "cat"."units" WHERE "owner" IN (
                    SELECT "id" FROM unnest(@p0) AS "source" ("id")
                )
                """,
            ],
            store.Sql.DeleteOwned(store.Model.GetCatalog<Nomenclature>(), new[] { Id, Other }).Select(statement => statement.Text).ToArray());
        Assert.Equal(new[] { Id, Other }, (Guid[]?)store.Sql.DeleteOwned(store.Model.GetCatalog<Nomenclature>(), new[] { Id, Other })[2].Parameters[0].Value);
    }

    [Fact]
    public void The_reasons_of_a_refused_insert_of_a_set_are_read_one_row_per_element()
    {
        using var store = CreateStore();

        // A row at the root has no parent to check: the flags of the parent are true for it.
        Assert.Equal($"""
            WITH "set" AS (
                SELECT * FROM unnest(@p0, @p1, @p2) AS "source" ("id", "parent", "code")
            )
            SELECT "id",
                ("set"."parent" IS NULL OR EXISTS (SELECT 1 FROM "cat"."nomenclature" WHERE "id" = "set"."parent")) AS "parent_exists",
                ("set"."parent" IS NULL OR COALESCE((SELECT "is_group" FROM "cat"."nomenclature" WHERE "id" = "set"."parent"), false)) AS "parent_is_group",
                EXISTS (SELECT 1 FROM "cat"."nomenclature" "stored" WHERE "stored"."id" = "set"."id") AS "id_taken",
                EXISTS (SELECT 1 FROM "cat"."nomenclature" "stored" WHERE "stored"."code" IS NOT DISTINCT FROM "set"."code" AND "set"."code" IS NOT NULL) AS "code_taken"
            FROM "set"
            """, store.Sql.Refusals(store.Model.GetCatalog<Nomenclature>(), new[] { Lens() }, inserting: true).Text);
    }

    [Fact]
    public void The_reasons_of_a_refused_update_of_a_set_name_every_check_and_the_tree_as_the_set_would_leave_it()
    {
        using var store = CreateStore();
        var contracts = new[]
        {
            new Contract { Id = Id, Code = "C-00001", Parent = Parent, Owner = Owner, Version = Read },
            new Contract { Id = Other, Code = "C-00002", Parent = null, Owner = Owner, Version = Read },
        };

        var statement = store.Sql.Refusals(store.Model.GetCatalog<Contract>(), contracts, inserting: false);

        Assert.StartsWith($"""
            WITH RECURSIVE "set" AS (
                SELECT * FROM unnest(@p0, @p1, @p2, @p3, @p4) AS "source" ("id", "version", "parent", "owner", "code")
            ),
            "above" AS (
                SELECT "set"."id", "element"."id" AS "ancestor", CASE WHEN "written"."id" IS NULL THEN "element"."parent" ELSE "written"."parent" END AS "parent"
                FROM "set"
                    JOIN "cat"."contracts" "element" ON "element"."id" = "set"."parent"
                    LEFT JOIN "set" "written" ON "written"."id" = "element"."id"
                UNION ALL
                SELECT "above"."id", "element"."id", CASE WHEN "written"."id" IS NULL THEN "element"."parent" ELSE "written"."parent" END
                FROM "above"
                    JOIN "cat"."contracts" "element" ON "element"."id" = "above"."parent"
                    LEFT JOIN "set" "written" ON "written"."id" = "element"."id"
            ) CYCLE "id", "ancestor" SET "visited" TO true DEFAULT false USING "trail"
            SELECT "id",
                EXISTS (SELECT 1 FROM "cat"."contracts" WHERE "id" = "set"."id") AS "stored",
                EXISTS (SELECT 1 FROM "cat"."contracts" WHERE "id" = "set"."id" AND ("xmin"::text)::bigint = "set"."version") AS "unchanged",
                COALESCE((SELECT "is_group" FROM "cat"."contracts" WHERE "id" = "set"."id"), false) AS "stored_is_group",
                ("set"."parent" IS NULL OR EXISTS (SELECT 1 FROM "cat"."contracts" WHERE "id" = "set"."parent")) AS "parent_exists",
                ("set"."parent" IS NULL OR COALESCE((SELECT "is_group" FROM "cat"."contracts" WHERE "id" = "set"."parent"), false)) AS "parent_is_group",
                ("set"."parent" IS NULL OR EXISTS (SELECT 1 FROM "cat"."contracts" WHERE "id" = "set"."parent" AND "owner" = "set"."owner")) AS "parent_owner",
                EXISTS (SELECT 1 FROM "cat"."partners" WHERE "id" = "set"."owner") AS "owner_exists",
                EXISTS (SELECT 1 FROM "cat"."contracts" WHERE "parent" = "set"."id" AND "owner" IS DISTINCT FROM "set"."owner") AS "children_of_another_owner",
                EXISTS (SELECT 1 FROM "above" WHERE "id" = "set"."id" AND "ancestor" = "set"."id") AS "cycle",
                EXISTS (SELECT 1 FROM "cat"."contracts" "stored" WHERE "stored"."owner" IS NOT DISTINCT FROM "set"."owner" AND "stored"."code" IS NOT DISTINCT FROM "set"."code" AND "stored"."id" <> "set"."id" AND "set"."code" IS NOT NULL) AS "code_taken"
            FROM "set"
            """, statement.Text);
    }

    [Fact]
    public void The_reasons_of_a_refused_delete_of_a_set_are_read_one_row_per_element()
    {
        using var store = CreateStore();

        Assert.Equal("""
            WITH "set" AS (
                SELECT * FROM unnest(@p0, @p1) AS "source" ("id", "version")
            )
            SELECT "id",
                EXISTS (SELECT 1 FROM "cat"."nomenclature" WHERE "id" = "set"."id") AS "stored",
                ("set"."version" = 0 OR EXISTS (SELECT 1 FROM "cat"."nomenclature" WHERE "id" = "set"."id" AND ("xmin"::text)::bigint = "set"."version")) AS "unchanged",
                EXISTS (SELECT 1 FROM "cat"."nomenclature" "child" WHERE "child"."parent" = "set"."id") AS "has_children"
            FROM "set"
            """, store.Sql.RowRefusals(store.Model.GetCatalog<Nomenclature>(), [(Id, 0L)]).Text);
    }

    [Fact]
    public void The_enumerations_and_the_nulls_of_a_set_go_as_their_integers_and_as_null_elements()
    {
        using var store = CreateStore();
        var offers = new[]
        {
            new Offer { Id = Id, Code = "000000001", Kind = OfferKind.Work, Delivery = DeliveryWay.Courier },
            new Offer { Id = Other, Code = "000000002", Kind = OfferKind.Service, Delivery = null },
        };

        var statement = store.Sql.InsertMany(store.Model.GetCatalog<Offer>(), offers);

        Assert.Equal(new[] { 1, 2 }, (int[]?)statement.Parameters[3].Value);
        Assert.Equal(new short?[] { 1, null }, (short?[]?)statement.Parameters[4].Value);
    }

    [Fact]
    public void In_a_store_that_keeps_tenants_every_row_of_a_set_carries_the_tenant_of_the_transaction()
    {
        using var store = new InfobaseStore(options => options
            .WithConnectionString("Host=localhost")
            .WithTenancy()
            .Catalog<Nomenclature>());
        var elements = new[] { Lens(), new Nomenclature { Id = Other, Code = "00000000002" } };

        var statement = store.Sql.InsertMany(store.Model.GetCatalog<Nomenclature>(), elements);

        Assert.Contains($"INSERT INTO \"cat\".\"nomenclature\" (\"tenant_id\", {NomenclatureColumns})", statement.Text);
        Assert.Contains("SELECT NULLIF(current_setting('infobase.tenant_id', true), '')::uuid, \"id\", \"code\", \"description\", \"parent\", \"is_group\", false, \"article\", \"default_unit\", \"service\"", statement.Text);
    }

    [Fact]
    public void The_code_series_of_the_elements_to_number_are_locked_by_an_advisory_lock_of_the_transaction()
    {
        using var store = CreateStore();

        // An owned catalog locks the series of every owner, in the order the scopes are given.
        var owners = store.Sql.LockSeries(store.Model.GetCatalog<Unit>(), [Other, Owner]);
        Assert.Equal("""
            SELECT pg_advisory_xact_lock(hashtextextended('cat.units|' || "source"."owner"::text, 0))
            FROM unnest(@p0) AS "source" ("owner")
            """, owners.Text);
        Assert.Equal(new[] { Other, Owner }, (Guid[]?)owners.Parameters[0].Value);

        // In a hierarchy the root is a series among the others, told by a parent that is NULL.
        var parents = store.Sql.LockSeries(store.Model.GetCatalog<Project>(), [null, Parent]);
        Assert.Equal("""
            SELECT pg_advisory_xact_lock(hashtextextended('cat.projects|' || coalesce("source"."parent"::text, ''), 0))
            FROM unnest(@p0) AS "source" ("parent")
            """, parents.Text);
        Assert.Equal(new Guid?[] { null, Parent }, (Guid?[]?)parents.Parameters[0].Value);

        // The whole catalog is one series: one key, and no parameter.
        var whole = store.Sql.LockSeries(store.Model.GetCatalog<Warehouse>(), []);
        Assert.Equal("SELECT pg_advisory_xact_lock(hashtextextended('cat.warehouses', 0))", whole.Text);
        Assert.Empty(whole.Parameters);
    }

    [Fact]
    public void The_greatest_code_stored_is_read_under_each_prefix_and_series_from_the_room_the_prefix_leaves()
    {
        using var store = CreateStore();

        Assert.Equal("""
            SELECT "series"."owner", "series"."prefix", "greatest"."code"
            FROM (SELECT DISTINCT "owner", "prefix" FROM unnest(@p0, @p1) AS "source" ("owner", "prefix")) AS "series"
            LEFT JOIN LATERAL (
                SELECT "stored"."code"
                FROM "cat"."units" "stored"
                WHERE "stored"."owner" = "series"."owner"
                  AND "stored"."code" >= "series"."prefix" || repeat('0', 5 - char_length("series"."prefix"))
                  AND "stored"."code" <= "series"."prefix" || repeat('9', 5 - char_length("series"."prefix"))
                ORDER BY "stored"."code" DESC
                LIMIT 1
            ) AS "greatest" ON true
            """, store.Sql.GreatestCodes(store.Model.GetCatalog<Unit>(), [(Owner, ""), (Owner, "AB")]).Text);

        Assert.Equal("""
            SELECT "series"."prefix", "greatest"."code"
            FROM (SELECT DISTINCT "prefix" FROM unnest(@p0) AS "source" ("prefix")) AS "series"
            LEFT JOIN LATERAL (
                SELECT "stored"."code"
                FROM "cat"."warehouses" "stored"
                WHERE "stored"."code" >= "series"."prefix" || repeat('0', 6 - char_length("series"."prefix"))
                  AND "stored"."code" <= "series"."prefix" || repeat('9', 6 - char_length("series"."prefix"))
                ORDER BY "stored"."code" DESC
                LIMIT 1
            ) AS "greatest" ON true
            """, store.Sql.GreatestCodes(store.Model.GetCatalog<Warehouse>(), [(null, "")]).Text);

        // The root has no parent to be equal to: its rows are read by the whole key of the index, backwards.
        Assert.Equal("""
            SELECT "series"."parent", "series"."prefix", "greatest"."code"
            FROM (SELECT DISTINCT "parent", "prefix" FROM unnest(@p0, @p1) AS "source" ("parent", "prefix") WHERE "parent" IS NOT NULL) AS "series"
            LEFT JOIN LATERAL (
                SELECT "stored"."code"
                FROM "cat"."projects" "stored"
                WHERE "stored"."parent" = "series"."parent"
                  AND "stored"."code" >= "series"."prefix" || repeat('0', 6 - char_length("series"."prefix"))
                  AND "stored"."code" <= "series"."prefix" || repeat('9', 6 - char_length("series"."prefix"))
                ORDER BY "stored"."code" DESC
                LIMIT 1
            ) AS "greatest" ON true
            UNION ALL
            SELECT NULL, "series"."prefix", "greatest"."code"
            FROM (SELECT DISTINCT "prefix" FROM unnest(@p0, @p1) AS "source" ("parent", "prefix") WHERE "parent" IS NULL) AS "series"
            LEFT JOIN LATERAL (
                SELECT "stored"."code"
                FROM "cat"."projects" "stored"
                WHERE "stored"."parent" IS NULL
                  AND "stored"."code" >= "series"."prefix" || repeat('0', 6 - char_length("series"."prefix"))
                  AND "stored"."code" <= "series"."prefix" || repeat('9', 6 - char_length("series"."prefix"))
                ORDER BY "stored"."parent" DESC, "stored"."code" DESC
                LIMIT 1
            ) AS "greatest" ON true
            """, store.Sql.GreatestCodes(store.Model.GetCatalog<Project>(), [(Parent, ""), (null, "AB")]).Text);

        var statement = store.Sql.GreatestCodes(store.Model.GetCatalog<Unit>(), [(Owner, ""), (Other, "AB")]);
        Assert.Equal(new[] { Owner, Other }, (Guid[]?)statement.Parameters[0].Value);
        Assert.Equal(new[] { "", "AB" }, (string[]?)statement.Parameters[1].Value);
    }

    [Fact]
    public void The_greatest_code_is_read_again_in_the_numbered_form_alone_where_the_first_read_found_another()
    {
        using var store = CreateStore();

        Assert.Equal("""
            SELECT "series"."owner", "series"."prefix", "greatest"."code"
            FROM (SELECT DISTINCT "owner", "prefix" FROM unnest(@p0, @p1) AS "source" ("owner", "prefix")) AS "series"
            LEFT JOIN LATERAL (
                SELECT "stored"."code"
                FROM "cat"."units" "stored"
                WHERE "stored"."owner" = "series"."owner"
                  AND "stored"."code" >= "series"."prefix" || repeat('0', 5 - char_length("series"."prefix"))
                  AND "stored"."code" <= "series"."prefix" || repeat('9', 5 - char_length("series"."prefix"))
                  AND char_length("stored"."code") = 5
                  AND left("stored"."code", char_length("series"."prefix")) = "series"."prefix"
                  AND substring("stored"."code" from char_length("series"."prefix") + 1) ~ '^[0-9]+$'
                ORDER BY "stored"."code" DESC
                LIMIT 1
            ) AS "greatest" ON true
            """, store.Sql.GreatestExactCodes(store.Model.GetCatalog<Unit>(), [(Owner, "AB")]).Text);
    }

    [Fact]
    public void An_element_is_moved_under_a_parent_by_one_statement_that_writes_its_parent_alone()
    {
        using var store = CreateStore();

        var statement = store.Sql.Move(store.Model.GetCatalog<Nomenclature>(), Id, Parent, Read);

        // What is under the element is not written: its parent alone is, and only while the row is of the version given.
        Assert.Equal($"""
            {Above.Replace("@p3", "@p0")}
            UPDATE "cat"."nomenclature" AS "stored"
            SET "parent" = @p0
            WHERE "stored"."id" = @p1
              AND ("stored"."xmin"::text)::bigint = @p2
              AND EXISTS (SELECT 1 FROM "cat"."nomenclature" WHERE "id" = @p0 AND "is_group")
              AND NOT EXISTS (SELECT 1 FROM "above" WHERE "id" = @p1)
            """, statement.Text);
        Assert.Equal(new object?[] { Parent, Id, Read }, statement.Parameters.Select(parameter => parameter.Value).ToArray());
    }

    [Fact]
    public void An_element_is_moved_to_the_root_where_there_is_nothing_to_check_but_the_version()
    {
        using var store = CreateStore();
        var catalog = store.Model.GetCatalog<Nomenclature>();

        Assert.Equal("""
            UPDATE "cat"."nomenclature" AS "stored"
            SET "parent" = NULL
            WHERE "stored"."id" = @p0
              AND ("stored"."xmin"::text)::bigint = @p1
            """, store.Sql.Move(catalog, Id, null, Read).Text);
        Assert.Equal("UPDATE \"cat\".\"nomenclature\" AS \"stored\"\nSET \"parent\" = NULL\nWHERE \"stored\".\"id\" = @p0", store.Sql.Move(catalog, Id, null).Text);
    }

    [Fact]
    public void A_move_into_an_owned_catalog_checks_that_the_parent_has_the_owner_the_element_is_stored_with()
    {
        using var store = CreateStore();

        // The owner is not among the parameters: a move writes the parent alone, and the element keeps the owner it is stored with.
        Assert.Equal("""
            WITH RECURSIVE "above" AS (
                SELECT "id", "parent" FROM "cat"."contracts" WHERE "id" = @p0
                UNION ALL
                SELECT "element"."id", "element"."parent" FROM "cat"."contracts" "element"
                    JOIN "above" ON "element"."id" = "above"."parent"
            ) CYCLE "id" SET "visited" TO true DEFAULT false USING "trail"
            UPDATE "cat"."contracts" AS "stored"
            SET "parent" = @p0
            WHERE "stored"."id" = @p1
              AND EXISTS (SELECT 1 FROM "cat"."contracts" WHERE "id" = @p0 AND "is_group" AND "owner" = "stored"."owner")
              AND NOT EXISTS (SELECT 1 FROM "above" WHERE "id" = @p1)
            """, store.Sql.Move(store.Model.GetCatalog<Contract>(), Id, Parent).Text);
    }

    [Fact]
    public void A_move_in_a_hierarchy_of_elements_checks_the_parent_and_never_the_kind()
    {
        using var store = CreateStore();

        Assert.Equal("""
            WITH RECURSIVE "above" AS (
                SELECT "id", "parent" FROM "cat"."jobs" WHERE "id" = @p0
                UNION ALL
                SELECT "element"."id", "element"."parent" FROM "cat"."jobs" "element"
                    JOIN "above" ON "element"."id" = "above"."parent"
            ) CYCLE "id" SET "visited" TO true DEFAULT false USING "trail"
            UPDATE "cat"."jobs" AS "stored"
            SET "parent" = @p0
            WHERE "stored"."id" = @p1
              AND EXISTS (SELECT 1 FROM "cat"."jobs" WHERE "id" = @p0)
              AND NOT EXISTS (SELECT 1 FROM "above" WHERE "id" = @p1)
            """, store.Sql.Move(store.Model.GetCatalog<Job>(), Id, Parent).Text);
    }

    [Fact]
    public void A_move_needs_a_hierarchical_catalog()
    {
        using var store = CreateStore();

        Assert.Equal(
            "'Infobase.Tests.Samples.Country' is not hierarchical, so it has no parents: MoveAsync needs a hierarchical catalog.",
            Assert.Throws<InvalidOperationException>(() => store.Sql.Move(store.Model.GetCatalog<Country>(), Id, Parent)).Message);
    }

    [Fact]
    public void The_reasons_of_a_refused_move_name_the_version_the_parent_and_the_ancestors()
    {
        using var store = CreateStore();

        var statement = store.Sql.MoveRefusals(store.Model.GetCatalog<Nomenclature>(), Id, Parent, Read);

        // A move checks the kind of nobody, the owner of nothing and what is under nothing: its flags are those of the element and of its parent.
        Assert.StartsWith(
            "SELECT EXISTS (SELECT 1 FROM \"cat\".\"nomenclature\" WHERE \"id\" = @p0) AS \"stored\", "
            + "EXISTS (SELECT 1 FROM \"cat\".\"nomenclature\" WHERE \"id\" = @p0 AND (\"xmin\"::text)::bigint = @p1) AS \"unchanged\", "
            + "EXISTS (SELECT 1 FROM \"cat\".\"nomenclature\" WHERE \"id\" = @p2) AS \"parent_exists\", "
            + "COALESCE((SELECT \"is_group\" FROM \"cat\".\"nomenclature\" WHERE \"id\" = @p2), false) AS \"parent_is_group\", "
            + "EXISTS (WITH RECURSIVE \"above\" AS (",
            statement.Text);
        Assert.EndsWith("SELECT 1 FROM \"above\" WHERE \"id\" = @p0) AS \"cycle\"", statement.Text);
        Assert.Equal(new object?[] { Id, Read, Parent }, statement.Parameters.Select(parameter => parameter.Value).ToArray());

        // A version of zero checked nothing, and an owned catalog looks for the parent with the owner the element is stored with.
        Assert.Equal(
            "SELECT EXISTS (SELECT 1 FROM \"cat\".\"nomenclature\" WHERE \"id\" = @p0) AS \"stored\"",
            store.Sql.MoveRefusals(store.Model.GetCatalog<Nomenclature>(), Id, null).Text);
        var owned = store.Sql.MoveRefusals(store.Model.GetCatalog<Contract>(), Id, Parent);
        Assert.StartsWith(
            "SELECT EXISTS (SELECT 1 FROM \"cat\".\"contracts\" WHERE \"id\" = @p0) AS \"stored\", "
            + "EXISTS (SELECT 1 FROM \"cat\".\"contracts\" WHERE \"id\" = @p1) AS \"parent_exists\", "
            + "COALESCE((SELECT \"is_group\" FROM \"cat\".\"contracts\" WHERE \"id\" = @p1), false) AS \"parent_is_group\", "
            + "EXISTS (SELECT 1 FROM \"cat\".\"contracts\" WHERE \"id\" = @p1 AND \"owner\" = (SELECT \"owner\" FROM \"cat\".\"contracts\" WHERE \"id\" = @p0)) AS \"parent_owner\", "
            + "EXISTS (WITH RECURSIVE \"above\" AS (",
            owned.Text);
        Assert.EndsWith("SELECT 1 FROM \"above\" WHERE \"id\" = @p0) AS \"cycle\"", owned.Text);
    }

    [Fact]
    public void A_predefined_element_is_read_by_its_name()
    {
        using var store = CreateStore();

        var statement = store.Sql.GetPredefined<Currency>("Usd");

        Assert.Equal($"""
            SELECT "id", "code", "description", "deletion_mark", "predefined", {Version}
            FROM "cat"."currencies"
            WHERE "predefined" = @p0
            """, statement.Text);
        Assert.Equal(["Usd"], statement.Parameters.Select(parameter => parameter.Value).ToArray());
    }

    [Fact]
    public void A_name_that_no_declaration_of_the_class_answers_is_refused_before_the_database_is_touched()
    {
        using var store = CreateStore();

        Assert.Equal(
            "The catalog 'currencies' has no predefined element named 'Uds': its predefined elements are 'Usd' and 'Eur'.",
            Assert.Throws<InvalidOperationException>(() => store.Sql.GetPredefined<Currency>("Uds")).Message);
        Assert.Equal(
            "The catalog 'countries' has no predefined elements: declare them in '" + typeof(Country).FullName + "' with [Predefined].",
            Assert.Throws<InvalidOperationException>(() => store.Sql.GetPredefined<Country>("Any")).Message);
    }

    [Fact]
    public void The_predefined_elements_stored_are_read_and_their_write_is_locked()
    {
        using var store = CreateStore();
        var catalog = store.Model.GetCatalog<Currency>();

        Assert.Equal("""
            SELECT "predefined", "id"
            FROM "cat"."currencies"
            WHERE "predefined" IS NOT NULL
            ORDER BY "predefined"
            """, store.Sql.StoredPredefined(catalog).Text);
        Assert.Equal(
            "SELECT pg_advisory_xact_lock(hashtextextended('cat.currencies|predefined', 0))",
            store.Sql.LockPredefined(catalog).Text);
    }

    [Fact]
    public void A_level_of_predefined_elements_is_inserted_as_a_set_with_their_names()
    {
        using var store = CreateStore();
        var elements = new[]
        {
            new Currency { Id = Id, Code = "USD", Description = "US dollar", Predefined = "Usd" },
            new Currency { Id = Other, Code = "EUR", Predefined = "Eur" },
        };

        var statement = store.Sql.InsertMany(store.Model.GetCatalog<Currency>(), elements);

        // The name is a column of the set like any other: only a write of the predefined elements gives the elements one.
        Assert.Equal($"""
            WITH "set" AS (
                SELECT * FROM unnest(@p0, @p1, @p2, @p3) AS "source" ("id", "code", "description", "predefined")
            ),
            "checked" AS (
                SELECT "id", "code", "description", "predefined", (
                    NOT EXISTS (SELECT 1 FROM "cat"."currencies" "stored" WHERE "stored"."id" = "set"."id")
                    AND NOT EXISTS (SELECT 1 FROM "cat"."currencies" "stored" WHERE "stored"."code" IS NOT DISTINCT FROM "set"."code")
                ) AS "ok"
                FROM "set"
            )
            INSERT INTO "cat"."currencies" ("id", "code", "description", "deletion_mark", "predefined")
            SELECT "id", "code", "description", false, "predefined"
            FROM "checked"
            WHERE (SELECT bool_and("ok") FROM "checked")
            RETURNING "id", ("xmin"::text)::bigint
            """, statement.Text);
        Assert.Equal(new[] { Id, Other }, (Guid[]?)statement.Parameters[0].Value);
        Assert.Equal(new[] { "Usd", "Eur" }, (string[]?)statement.Parameters[3].Value);
    }

    [Fact]
    public void An_insert_stores_no_name_and_an_update_never_writes_the_column()
    {
        using var store = CreateStore();
        var catalog = store.Model.GetCatalog<Currency>();
        var element = new Currency { Id = Id, Code = "GBP", Description = "Pound", Predefined = "Gbp", Version = Read };
        InfobaseSession.Prepare(catalog, element, inserting: true);

        var insert = store.Sql.Insert(catalog, element);

        Assert.Equal($"""
            INSERT INTO "cat"."currencies" ("id", "code", "description", "deletion_mark", "predefined")
            VALUES
                (@p0, @p1, @p2, false, @p3)
            {Returning}
            """, insert.Text);
        Assert.Equal(DBNull.Value, insert.Parameters[3].Value);
        Assert.Null(element.Predefined);

        // The element carries the name it was read with, and the update leaves the column alone.
        element.Predefined = "Gbp";
        Assert.Equal($"""
            UPDATE "cat"."currencies" AS "stored"
            SET "code" = @p0, "description" = @p1
            WHERE "stored"."id" = @p2
              AND ("stored"."xmin"::text)::bigint = @p3
            {Returning}
            """, store.Sql.Update(catalog, element).Text);
        Assert.DoesNotContain("\"predefined\"", store.Sql.UpdateMany(catalog, [element]).Text);
    }

    [Fact]
    public void A_predefined_element_is_never_deleted_alone_or_in_a_set()
    {
        using var store = CreateStore();
        var catalog = store.Model.GetCatalog<Currency>();

        Assert.Equal("""
            DELETE FROM "cat"."currencies" WHERE "id" = @p0 AND ("xmin"::text)::bigint = @p1
                AND "predefined" IS NULL
            """, store.Sql.Delete(catalog, Id, Read).Text);
        Assert.Equal($"""
            WITH "set" AS (
                SELECT * FROM unnest(@p0, @p1) AS "source" ("id", "version")
            ),
            "checked" AS (
                SELECT "id", "version", (
                    EXISTS (SELECT 1 FROM "cat"."currencies" WHERE "id" = "set"."id")
                    AND ("set"."version" = 0 OR EXISTS (SELECT 1 FROM "cat"."currencies" WHERE "id" = "set"."id" AND ("xmin"::text)::bigint = "set"."version"))
                    AND NOT EXISTS (SELECT 1 FROM "cat"."currencies" WHERE "id" = "set"."id" AND "predefined" IS NOT NULL)
                ) AS "ok"
                FROM "set"
            ),
            "deleted" AS (
                DELETE FROM "cat"."currencies"
                WHERE "id" IN (SELECT "id" FROM "checked")
                  AND (SELECT bool_and("ok") FROM "checked")
                RETURNING "id"
            )
            SELECT "id" FROM "deleted"
            """, store.Sql.DeleteMany(catalog, [(Id, 0L), (Other, Read)]).Text);
    }

    [Fact]
    public void The_owner_of_a_predefined_element_is_not_deleted_however_deep_it_is_owned()
    {
        using var store = CreateStore();

        // The delete would take the elements of the catalogs the element owns with it: none of them may be predefined.
        Assert.Equal("""
            DELETE FROM "cat"."vehicles" WHERE "id" = @p0
                AND "predefined" IS NULL
                AND NOT EXISTS (SELECT 1 FROM "cat"."treads" WHERE "owner" IN (
                    SELECT "id" FROM "cat"."wheels" WHERE "owner" = @p0
                ) AND "predefined" IS NOT NULL)
                AND NOT EXISTS (SELECT 1 FROM "cat"."wheels" WHERE "owner" = @p0 AND "predefined" IS NOT NULL)
            """, store.Sql.Delete(store.Model.GetCatalog<Vehicle>(), Id).Text);
        Assert.Contains("""
                    AND NOT EXISTS (SELECT 1 FROM "cat"."treads" WHERE "owner" IN (
                        SELECT "id" FROM "cat"."wheels" WHERE "owner" = "set"."id"
                    ) AND "predefined" IS NOT NULL)
                    AND NOT EXISTS (SELECT 1 FROM "cat"."wheels" WHERE "owner" = "set"."id" AND "predefined" IS NOT NULL)
                ) AS "ok"
            """, store.Sql.DeleteMany(store.Model.GetCatalog<Vehicle>(), [(Id, 0L)]).Text);
    }

    [Fact]
    public void A_mark_reaches_no_predefined_element()
    {
        using var store = CreateStore();
        var model = store.Model;

        // The element itself: a flat catalog keeps its seed to the id.
        var own = store.Sql.SetDeletionMark(model.GetCatalog<Currency>(), Id, mark: true, version: Read);
        Assert.Equal("""
            UPDATE "cat"."currencies" SET "deletion_mark" = @p2
            WHERE "id" IN (
                SELECT "id" FROM "cat"."currencies" WHERE "id" = @p0 AND ("xmin"::text)::bigint = @p1 AND "predefined" IS NULL
            )
            """, Assert.Single(own).Text);

        // What is under it: the tree carries the names, and nothing is written when one is among its rows.
        var under = store.Sql.SetDeletionMark(model.GetCatalog<Category>(), Id, mark: false);
        Assert.Equal($"""
            WITH RECURSIVE "tree" AS (
                SELECT "id", "predefined" FROM "cat"."categories" WHERE "id" = @p0 AND "predefined" IS NULL
                UNION ALL
                SELECT "element"."id", "element"."predefined" FROM "cat"."categories" "element" JOIN "tree" ON "element"."parent" = "tree"."id"
            ) CYCLE "id" SET "visited" TO true DEFAULT false USING "trail"
            UPDATE "cat"."categories" SET "deletion_mark" = @p1
            WHERE "id" IN (SELECT "id" FROM "tree" WHERE NOT "visited")
              AND NOT EXISTS (SELECT 1 FROM "tree" WHERE "predefined" IS NOT NULL)
            """, under[0].Text);
        Assert.Equal(new object?[] { Id, false }, under[0].Parameters.Select(parameter => parameter.Value).ToArray());

        // What it owns: the first statement looks for a predefined element in the catalogs the element owns, as they get their mark from the statements after.
        var owns = store.Sql.SetDeletionMark(model.GetCatalog<Vehicle>(), Id, mark: true);
        Assert.Equal("""
            UPDATE "cat"."vehicles" SET "deletion_mark" = @p1
            WHERE "id" IN (
                SELECT "id" FROM "cat"."vehicles" WHERE "id" = @p0 AND "predefined" IS NULL
                      AND NOT EXISTS (SELECT 1 FROM "cat"."treads" WHERE "owner" IN (
                          SELECT "id" FROM "cat"."wheels" WHERE "owner" = @p0
                      ) AND "predefined" IS NOT NULL)
                      AND NOT EXISTS (SELECT 1 FROM "cat"."wheels" WHERE "owner" = @p0 AND "predefined" IS NOT NULL)
            )
            """, owns[0].Text);
        Assert.Equal(3, owns.Count);

        // Both, and what it owns under it: the owned elements are looked for under the element and everything under it.
        var both = store.Sql.SetDeletionMark(model.GetCatalog<Depot>(), Id, mark: true);
        Assert.Equal("""
            WITH RECURSIVE "tree" AS (
                SELECT "id", "predefined" FROM "cat"."depots" WHERE "id" = @p0 AND "predefined" IS NULL
                  AND NOT EXISTS (SELECT 1 FROM "cat"."forklifts" WHERE "owner" IN (
                      WITH RECURSIVE "owners" AS (
                          SELECT "id" FROM "cat"."depots" WHERE "id" = @p0
                          UNION ALL
                          SELECT "element"."id" FROM "cat"."depots" "element" JOIN "owners" ON "element"."parent" = "owners"."id"
                      ) CYCLE "id" SET "visited" TO true DEFAULT false USING "trail"
                      SELECT "id" FROM "owners" WHERE NOT "visited"
                  ) AND "predefined" IS NOT NULL)
                UNION ALL
                SELECT "element"."id", "element"."predefined" FROM "cat"."depots" "element" JOIN "tree" ON "element"."parent" = "tree"."id"
            ) CYCLE "id" SET "visited" TO true DEFAULT false USING "trail"
            UPDATE "cat"."depots" SET "deletion_mark" = @p1
            WHERE "id" IN (SELECT "id" FROM "tree" WHERE NOT "visited")
              AND NOT EXISTS (SELECT 1 FROM "tree" WHERE "predefined" IS NOT NULL)
            """, both[0].Text);
    }

    [Fact]
    public void The_reasons_of_a_refused_delete_or_mark_name_the_predefined_element_in_the_way()
    {
        using var store = CreateStore();
        var model = store.Model;

        // The name as the row stores it, and NULL when the element is not predefined.
        Assert.Equal(
            "SELECT EXISTS (SELECT 1 FROM \"cat\".\"currencies\" WHERE \"id\" = @p0) AS \"stored\", "
            + "(SELECT \"predefined\" FROM \"cat\".\"currencies\" WHERE \"id\" = @p0) AS \"predefined\"",
            store.Sql.RowRefusals(model.GetCatalog<Currency>(), Id).Text);

        // A delete takes what the element owns with it; in a hierarchical catalog a mark also reaches what is under it.
        var owns = store.Sql.RowRefusals(model.GetCatalog<Vehicle>(), Id).Text;
        Assert.EndsWith(
            "(SELECT \"predefined\" FROM \"cat\".\"vehicles\" WHERE \"id\" = @p0) AS \"predefined\", "
            + "(EXISTS (SELECT 1 FROM \"cat\".\"treads\" WHERE \"owner\" IN (\n    SELECT \"id\" FROM \"cat\".\"wheels\" WHERE \"owner\" = @p0\n) "
            + "AND \"predefined\" IS NOT NULL) OR EXISTS (SELECT 1 FROM \"cat\".\"wheels\" WHERE \"owner\" = @p0 AND \"predefined\" IS NOT NULL)) AS \"owns_predefined\"",
            owns);
        var under = store.Sql.RowRefusals(model.GetCatalog<Category>(), Id).Text;
        Assert.Contains("(EXISTS (WITH RECURSIVE \"under\" AS (\n    SELECT \"id\", \"predefined\" FROM \"cat\".\"categories\" WHERE \"id\" = @p0", under);
        Assert.EndsWith("SELECT 1 FROM \"under\" WHERE \"predefined\" IS NOT NULL)) AS \"reaches_predefined\"", under);
        Assert.Contains(" AS \"owns_predefined\"", store.Sql.RowRefusals(model.GetCatalog<Depot>(), Id).Text);
        Assert.Contains(" AS \"reaches_predefined\"", store.Sql.RowRefusals(model.GetCatalog<Depot>(), Id).Text);

        // A set answers one row per element, and a catalog out of the way answers no flag at all.
        Assert.Contains(
            "    (SELECT \"predefined\" FROM \"cat\".\"vehicles\" WHERE \"id\" = \"set\".\"id\") AS \"predefined\",\n",
            store.Sql.RowRefusals(model.GetCatalog<Vehicle>(), [(Id, 0L)]).Text);
        Assert.DoesNotContain("predefined", store.Sql.RowRefusals(model.GetCatalog<Nomenclature>(), Id).Text);
        Assert.DoesNotContain("predefined", store.Sql.RowRefusals(model.GetCatalog<Partner>(), Id).Text);
    }

    // The empty reference as SQL writes it: a check lets it pass as it lets a NULL pass.
    private const string NoElement = "'00000000-0000-0000-0000-000000000000'::uuid";

    // The registers and the catalogs of the samples which hold references, and the catalogs they name.
    private static InfobaseStore CreateReferenceStore(bool checkReferences = false) => new(options =>
    {
        options.WithConnectionString("Host=localhost")
            .Register<Discount>()
            .Register<PartnerStockMovement>()
            .Catalog<Nomenclature>()
            .Catalog<Partner>()
            .Catalog<Currency>()
            .Catalog<Deal>();

        if (checkReferences)
        {
            options.WithReferenceChecks();
        }
    });

    [Fact]
    public void Without_the_check_a_requisite_which_is_a_reference_is_written_as_any_requisite()
    {
        using var store = CreateReferenceStore();

        var statement = store.Sql.Insert(store.Model.GetCatalog<Deal>(), new Deal { Id = Id, Code = "00001", Description = "Big", Partner = Owner, Currency = null });

        Assert.Equal($"""
            INSERT INTO "cat"."deals" ("id", "code", "description", "deletion_mark", "partner", "currency")
            VALUES
                (@p0, @p1, @p2, false, @p3, @p4)
            {Returning}
            """, statement.Text);

        // A reference goes to PostgreSQL as the id it holds, and a nullable one as that or as NULL.
        Assert.Equal(new object?[] { Id, "00001", "Big", Owner, DBNull.Value }, statement.Parameters.Select(parameter => parameter.Value).ToArray());
    }

    [Fact]
    public void Where_the_store_checks_references_an_insert_and_an_update_check_that_every_reference_names_a_stored_element()
    {
        using var store = CreateReferenceStore(checkReferences: true);
        var element = new Deal { Id = Id, Code = "00001", Description = "Big", Partner = Owner, Currency = null, Version = Read };

        var inserted = store.Sql.Insert(store.Model.GetCatalog<Deal>(), element);
        var updated = store.Sql.Update(store.Model.GetCatalog<Deal>(), element);

        // NULL and the empty reference name no element, and pass: a NULL where the requisite is nullable, the empty reference everywhere.
        // A parameter is cast to an id: PostgreSQL cannot tell the type of a parameter which is NULL from a test for NULL.
        Assert.Equal($"""
            INSERT INTO "cat"."deals" ("id", "code", "description", "deletion_mark", "partner", "currency")
            SELECT @p0, @p1, @p2, false, @p3, @p4
            WHERE (@p3::uuid = {NoElement} OR EXISTS (SELECT 1 FROM "cat"."partners" WHERE "id" = @p3::uuid))
              AND (@p4::uuid IS NULL OR @p4::uuid = {NoElement} OR EXISTS (SELECT 1 FROM "cat"."currencies" WHERE "id" = @p4::uuid))
            {Returning}
            """, inserted.Text);
        Assert.Equal($"""
            UPDATE "cat"."deals" AS "stored"
            SET "code" = @p0, "description" = @p1, "partner" = @p2, "currency" = @p3
            WHERE "stored"."id" = @p4
              AND ("stored"."xmin"::text)::bigint = @p5
              AND (@p2::uuid = {NoElement} OR EXISTS (SELECT 1 FROM "cat"."partners" WHERE "id" = @p2::uuid))
              AND (@p3::uuid IS NULL OR @p3::uuid = {NoElement} OR EXISTS (SELECT 1 FROM "cat"."currencies" WHERE "id" = @p3::uuid))
            {Returning}
            """, updated.Text);
        Assert.Equal(new object?[] { "00001", "Big", Owner, DBNull.Value, Id, Read }, updated.Parameters.Select(parameter => parameter.Value).ToArray());
    }

    [Fact]
    public void The_reasons_of_a_refused_write_say_of_each_reference_whether_it_names_a_stored_element_where_the_store_checks_them()
    {
        using var plain = CreateReferenceStore();
        using var checking = CreateReferenceStore(checkReferences: true);
        var element = new Deal { Id = Id, Code = "00001", Partner = Owner, Currency = null, Version = Read };

        var statement = checking.Sql.Refusals(checking.Model.GetCatalog<Deal>(), element);

        Assert.Equal(
            $"SELECT EXISTS (SELECT 1 FROM \"cat\".\"deals\" WHERE \"id\" = @p0) AS \"stored\", "
            + "EXISTS (SELECT 1 FROM \"cat\".\"deals\" WHERE \"id\" = @p0 AND (\"xmin\"::text)::bigint = @p1) AS \"unchanged\", "
            + $"(@p2::uuid = {NoElement} OR EXISTS (SELECT 1 FROM \"cat\".\"partners\" WHERE \"id\" = @p2::uuid)) AS \"partner_exists\", "
            + $"(@p3::uuid IS NULL OR @p3::uuid = {NoElement} OR EXISTS (SELECT 1 FROM \"cat\".\"currencies\" WHERE \"id\" = @p3::uuid)) AS \"currency_exists\"",
            statement.Text);
        Assert.Equal(new object?[] { Id, Read, Owner, DBNull.Value }, statement.Parameters.Select(parameter => parameter.Value).ToArray());
        Assert.DoesNotContain("_exists", plain.Sql.Refusals(plain.Model.GetCatalog<Deal>(), element).Text);
    }

    [Fact]
    public void Where_the_store_checks_references_a_set_is_checked_for_every_reference_and_sent_as_the_ids_it_holds()
    {
        using var store = CreateReferenceStore(checkReferences: true);
        var deals = new[]
        {
            new Deal { Id = Id, Code = "00001", Description = "Big", Partner = Owner, Currency = null },
            new Deal { Id = Other, Code = "00002", Partner = Ref<Partner>.Empty, Currency = Guid.Empty },
        };

        var statement = store.Sql.InsertMany(store.Model.GetCatalog<Deal>(), deals);

        Assert.Equal($"""
            WITH "set" AS (
                SELECT * FROM unnest(@p0, @p1, @p2, @p3, @p4) AS "source" ("id", "code", "description", "partner", "currency")
            ),
            "checked" AS (
                SELECT "id", "code", "description", "partner", "currency", (
                    NOT EXISTS (SELECT 1 FROM "cat"."deals" "stored" WHERE "stored"."id" = "set"."id")
                    AND NOT EXISTS (SELECT 1 FROM "cat"."deals" "stored" WHERE "stored"."code" IS NOT DISTINCT FROM "set"."code")
                    AND ("set"."partner" = {NoElement} OR EXISTS (SELECT 1 FROM "cat"."partners" WHERE "id" = "set"."partner"))
                    AND ("set"."currency" IS NULL OR "set"."currency" = {NoElement} OR EXISTS (SELECT 1 FROM "cat"."currencies" WHERE "id" = "set"."currency"))
                ) AS "ok"
                FROM "set"
            )
            INSERT INTO "cat"."deals" ("id", "code", "description", "deletion_mark", "partner", "currency")
            SELECT "id", "code", "description", false, "partner", "currency"
            FROM "checked"
            WHERE (SELECT bool_and("ok") FROM "checked")
            RETURNING "id", ("xmin"::text)::bigint
            """, statement.Text);

        // A reference is an array of the ids it holds, and a nullable one a nullable array.
        Assert.Equal(new[] { Owner, Guid.Empty }, (Guid[]?)statement.Parameters[3].Value);
        Assert.Equal(new Guid?[] { null, Guid.Empty }, (Guid?[]?)statement.Parameters[4].Value);
    }

    [Fact]
    public void An_update_of_a_set_is_checked_for_every_reference_too()
    {
        using var store = CreateReferenceStore(checkReferences: true);
        var deals = new[]
        {
            new Deal { Id = Id, Code = "00001", Partner = Owner, Currency = null, Version = Read },
            new Deal { Id = Other, Code = "00002", Partner = Owner, Currency = Guid.Empty, Version = Read },
        };

        var statement = store.Sql.UpdateMany(store.Model.GetCatalog<Deal>(), deals);

        Assert.Contains(
            "\n\"checked\" AS (\n"
            + $"    SELECT \"id\", \"code\", \"description\", \"partner\", \"currency\", \"version\", (\n"
            + $"        EXISTS (SELECT 1 FROM \"cat\".\"deals\" \"stored\" WHERE \"stored\".\"id\" = \"set\".\"id\" AND (\"stored\".\"xmin\"::text)::bigint = \"set\".\"version\")\n"
            + $"        AND (\"set\".\"partner\" = {NoElement} OR EXISTS (SELECT 1 FROM \"cat\".\"partners\" WHERE \"id\" = \"set\".\"partner\"))\n"
            + $"        AND (\"set\".\"currency\" IS NULL OR \"set\".\"currency\" = {NoElement} OR EXISTS (SELECT 1 FROM \"cat\".\"currencies\" WHERE \"id\" = \"set\".\"currency\"))\n"
            + "        AND NOT EXISTS (SELECT 1 FROM \"cat\".\"deals\" \"stored\" WHERE \"stored\".\"code\" IS NOT DISTINCT FROM \"set\".\"code\" AND \"stored\".\"id\" <> \"set\".\"id\")\n",
            statement.Text);
        Assert.Equal(new[] { Read, Read }, (long[]?)statement.Parameters[5].Value);
    }

    [Fact]
    public void The_reasons_of_a_refused_set_say_of_each_reference_whether_it_names_a_stored_element()
    {
        using var store = CreateReferenceStore(checkReferences: true);

        var statement = store.Sql.Refusals(store.Model.GetCatalog<Deal>(), new[] { new Deal { Id = Id, Code = "00001", Partner = Owner } }, inserting: true);

        Assert.Equal($"""
            WITH "set" AS (
                SELECT * FROM unnest(@p0, @p1, @p2, @p3) AS "source" ("id", "code", "partner", "currency")
            )
            SELECT "id",
                ("set"."partner" = {NoElement} OR EXISTS (SELECT 1 FROM "cat"."partners" WHERE "id" = "set"."partner")) AS "partner_exists",
                ("set"."currency" IS NULL OR "set"."currency" = {NoElement} OR EXISTS (SELECT 1 FROM "cat"."currencies" WHERE "id" = "set"."currency")) AS "currency_exists",
                EXISTS (SELECT 1 FROM "cat"."deals" "stored" WHERE "stored"."id" = "set"."id") AS "id_taken",
                EXISTS (SELECT 1 FROM "cat"."deals" "stored" WHERE "stored"."code" IS NOT DISTINCT FROM "set"."code") AS "code_taken"
            FROM "set"
            """, statement.Text);
    }

    [Fact]
    public void What_refers_to_an_element_is_read_from_every_field_which_is_a_reference_to_it()
    {
        using var store = CreateReferenceStore();
        var partner = Guid.NewGuid();

        var statement = store.Sql.UsedBy<Partner>(partner);

        Assert.Equal($"""
            SELECT "use"."is_register", "use"."name", "use"."field", "use"."count"
            FROM (
                SELECT true AS "is_register", 'partner_stock' AS "name", 'Partner' AS "field", count(*) AS "count"
                FROM "reg"."partner_stock" "stored" WHERE "stored"."partner" = @p0
                UNION ALL
                SELECT false AS "is_register", 'deals' AS "name", 'Partner' AS "field", count(*) AS "count"
                FROM "cat"."deals" "stored" WHERE "stored"."partner" = @p0
            ) AS "use"
            WHERE @p0 <> {NoElement} AND "use"."count" > 0
            ORDER BY "use"."name", "use"."is_register", "use"."field"
            """, statement.Text);
        Assert.Equal(new object?[] { partner }, statement.Parameters.Select(parameter => parameter.Value).ToArray());
    }

    [Fact]
    public void A_catalog_nothing_refers_to_answers_no_row_and_the_empty_reference_is_referred_to_by_nothing()
    {
        using var store = new InfobaseStore(options => options
            .WithConnectionString("Host=localhost")
            .Catalog<Country>());

        var statement = store.Sql.UsedBy<Country>(Guid.Empty);

        Assert.Equal($"""
            SELECT "use"."is_register", "use"."name", "use"."field", "use"."count"
            FROM (
                SELECT false AS "is_register", '' AS "name", '' AS "field", 0::bigint AS "count" WHERE false
            ) AS "use"
            WHERE @p0 <> {NoElement} AND "use"."count" > 0
            ORDER BY "use"."name", "use"."is_register", "use"."field"
            """, statement.Text);
        Assert.Equal(Guid.Empty, statement.Parameters[0].Value);
    }

    [Catalog("bare", DescriptionLength = 0)]
    private sealed class Bare : CatalogElement
    {
    }

    // A third level under the packages: the nomenclature owns the units, the units the packages, and the packages the labels.
    [Catalog("labels", Owner = typeof(Package))]
    private sealed class Label : CatalogElement
    {
    }

    [Catalog("loose", CodeLength = 4, CodeSeries = CodeSeries.None)]
    private sealed class Loose : CatalogElement
    {
    }

    // Groups and elements with a code and no description.
    [Catalog("terse", Hierarchy = CatalogHierarchy.GroupsAndElements, CodeLength = 5, DescriptionLength = 0)]
    private sealed class Terse : CatalogElement
    {
    }

    // A third level under the vehicles: the vehicles own the wheels, the wheels the treads, and the front wheel owns a predefined tread.
    [Catalog("treads", Owner = typeof(Wheel))]
    private sealed class Tread : CatalogElement
    {
        [Predefined(Owner = nameof(Wheel.Front))]
        public static Tread Summer => new();
    }

    // Depots in groups and elements, with a predefined group that owns a predefined forklift.
    [Catalog("depots", Hierarchy = CatalogHierarchy.GroupsAndElements)]
    private sealed class Depot : CatalogElement
    {
        [Predefined]
        public static Depot North => new() { IsGroup = true, Description = "North" };
    }

    [Catalog("forklifts", Owner = typeof(Depot))]
    private sealed class Forklift : CatalogElement
    {
        [Predefined(Owner = nameof(Depot.North))]
        public static Forklift One => new();
    }
}
