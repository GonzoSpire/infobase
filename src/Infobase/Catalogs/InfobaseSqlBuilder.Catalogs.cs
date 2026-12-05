using System.Linq.Expressions;
using Infobase.Catalogs;

namespace Infobase;

public sealed partial class InfobaseSqlBuilder
{
    // A cycle made without the library would never end a recursive query: the traversal stops at a repeated id instead.
    // PostgreSQL parses the clause with its path column named; "trail" is apart from any column of the queries.
    private const string Visited = " CYCLE \"id\" SET \"visited\" TO true DEFAULT false USING \"trail\"\n";

    // The version of an element is the number of the transaction that wrote its row last, which PostgreSQL keeps in xmin.
    private const string VersionColumn = "(\"xmin\"::text)::bigint AS \"version\"";
    private const string StoredVersion = "(\"stored\".\"xmin\"::text)::bigint";
    private const string RowVersion = "(\"xmin\"::text)::bigint";

    /// <summary>The schema of the catalogs and the table and the indexes of every catalog.</summary>
    private string CatalogScript()
    {
        if (_model.Catalogs.Count == 0)
        {
            return string.Empty;
        }

        var sql = new SqlText();
        sql.AppendLine("CREATE SCHEMA IF NOT EXISTS \"cat\";");
        foreach (var catalog in _model.Catalogs)
        {
            sql.AppendLine(CreateCatalogTable(catalog));
            if (catalog.IsHierarchical)
            {
                sql.AppendLine(CreateParentIndex(catalog));
            }

            if (catalog.IsOwned)
            {
                sql.AppendLine(CreateOwnerIndex(catalog));
            }

            if (catalog.HasCode && catalog.CodeSeries != CodeSeries.None)
            {
                sql.AppendLine(CreateCodeIndex(catalog));
            }

            if (_tenancy is not null)
            {
                sql.AppendLine(RowSecurity("cat", catalog.Name));
            }
        }

        return sql.Build().Text;
    }

    private string CreateCatalogTable(CatalogDefinition catalog)
    {
        var columns = new List<string>();
        if (_tenancy is not null)
        {
            columns.Add($"    {_tenancy.QuotedColumnName} uuid NOT NULL");
        }

        columns.Add("    \"id\" uuid NOT NULL");
        if (catalog.HasCode)
        {
            columns.Add($"    \"code\" varchar({catalog.CodeLength})");
        }

        if (catalog.HasDescription)
        {
            columns.Add($"    \"description\" varchar({catalog.DescriptionLength})");
        }

        if (catalog.IsHierarchical)
        {
            columns.Add("    \"parent\" uuid");
        }

        if (catalog.HasGroups)
        {
            columns.Add("    \"is_group\" boolean NOT NULL");
        }

        if (catalog.IsOwned)
        {
            columns.Add("    \"owner\" uuid");
        }

        columns.Add("    \"deletion_mark\" boolean NOT NULL");
        columns.AddRange(catalog.Requisites.Select(field => $"    {field.QuotedColumnName} {field.SqlType}"));
        columns.Add($"    CONSTRAINT {Naming.Quote("pk_" + catalog.Name)} PRIMARY KEY ({QuoteColumns(WithTenant(["id"]))})");
        return $"CREATE TABLE IF NOT EXISTS {catalog.QuotedTableName} (\n{string.Join(",\n", columns)}\n);";
    }

    // The parent column serves the children of a parent, and the check that a group has none.
    private string CreateParentIndex(CatalogDefinition catalog) =>
        $"CREATE INDEX IF NOT EXISTS {Naming.Quote("ix_" + catalog.Name + "_parent")} ON {catalog.QuotedTableName} ({QuoteColumns(WithTenant(["parent"]))});";

    private string CreateOwnerIndex(CatalogDefinition catalog) =>
        $"CREATE INDEX IF NOT EXISTS {Naming.Quote("ix_" + catalog.Name + "_owner")} ON {catalog.QuotedTableName} ({QuoteColumns(WithTenant(["owner"]))});";

    // A NULL is no value to a unique index unless told so, and the elements of the root of a hierarchy have no parent.
    // Only a group may have no code: the rows without one stay out of the index, or two of them would meet on it.
    private string CreateCodeIndex(CatalogDefinition catalog) =>
        $"CREATE UNIQUE INDEX IF NOT EXISTS {Naming.Quote("ux_" + catalog.Name + "_code")} ON {catalog.QuotedTableName} ({QuoteColumns(WithTenant(CodeKey(catalog)))}) NULLS NOT DISTINCT{(catalog.HasGroups ? " WHERE \"code\" IS NOT NULL" : string.Empty)};";

    /// <summary>
    /// The columns a code is unique by: the code, and what the series of the catalog puts in front
    /// of it. The tenant of the store comes before them all: a code is unique within a tenant.
    /// </summary>
    private static List<string> CodeKey(CatalogDefinition catalog) => catalog.CodeSeries switch
    {
        CodeSeries.WithinOwner => ["owner", "code"],
        CodeSeries.WithinParent => ["parent", "code"],
        _ => ["code"],
    };

    /// <summary>What a reader of a catalog answers: every column it stores, then the version of the row.</summary>
    private static string SelectedColumns(CatalogDefinition catalog) => $"{QuoteColumns(catalog.Columns)}, {VersionColumn}";

    /// <summary>The element of a catalog with the id, with every column the catalog stores.</summary>
    public SqlStatement Get<T>(Guid id)
        where T : CatalogElement
    {
        var catalog = _model.GetCatalog(typeof(T));
        var sql = new SqlText();
        sql.Append($"SELECT {SelectedColumns(catalog)}\nFROM {catalog.QuotedTableName}\nWHERE \"id\" = {sql.Param(id)}");
        return sql.Build();
    }

    /// <summary>
    /// The first element of a catalog with the code, in the order of the catalog. The series of
    /// the catalog says what tells an element from another with the same code: an owner, or a
    /// parent, where the elements of the root share one series.
    /// </summary>
    /// <param name="code">The code of the element.</param>
    /// <param name="owner">
    /// The owner of the element: the series WithinOwner needs it, and any owned catalog takes it
    /// to narrow the search.
    /// </param>
    /// <param name="parent">
    /// The parent of the element: the series WithinParent takes null for the root, and any
    /// hierarchical catalog takes it to narrow the search.
    /// </param>
    /// <exception cref="InvalidOperationException">
    /// The catalog has no code, the series needs a scope that is not given, or a scope is given
    /// that the catalog does not store.
    /// </exception>
    public SqlStatement FindByCode<T>(string code, Guid? owner = null, Guid? parent = null)
        where T : CatalogElement
    {
        var catalog = _model.GetCatalog(typeof(T));
        if (!catalog.HasCode)
        {
            throw new InvalidOperationException(
                $"The catalog '{catalog.Name}' has no code: give it CodeLength to find its elements by code.");
        }

        CheckScope(catalog, owner, parent);
        if (catalog.CodeSeries == CodeSeries.WithinOwner && owner is null)
        {
            throw new InvalidOperationException(
                $"The codes of the catalog '{catalog.Name}' are unique within an owner: give the owner of the element to find.");
        }

        var sql = new SqlText();
        sql.Append($"SELECT {SelectedColumns(catalog)}\nFROM {catalog.QuotedTableName}\nWHERE \"code\" = {sql.Param(code)}");
        if (owner is not null)
        {
            sql.Append($" AND \"owner\" = {sql.Param(owner)}");
        }

        if (catalog.IsHierarchical && (parent is not null || catalog.CodeSeries == CodeSeries.WithinParent))
        {
            sql.Append(parent is null ? " AND \"parent\" IS NULL" : $" AND \"parent\" = {sql.Param(parent)}");
        }

        sql.Append($"\nORDER BY {Order(catalog)}\nLIMIT 1");
        return sql.Build();
    }

    /// <summary>
    /// The first element of a catalog with the description, in the order of the catalog: a
    /// description is not checked for uniqueness.
    /// </summary>
    /// <exception cref="InvalidOperationException">The catalog has no description.</exception>
    public SqlStatement FindByDescription<T>(string description)
        where T : CatalogElement
    {
        var catalog = _model.GetCatalog(typeof(T));
        if (!catalog.HasDescription)
        {
            throw new InvalidOperationException(
                $"The catalog '{catalog.Name}' has no description: give it DescriptionLength to find its elements by description.");
        }

        var sql = new SqlText();
        sql.Append($"SELECT {SelectedColumns(catalog)}\nFROM {catalog.QuotedTableName}\nWHERE \"description\" = {sql.Param(description)}")
            .Append($"\nORDER BY {Order(catalog)}\nLIMIT 1");
        return sql.Build();
    }

    /// <summary>
    /// The stored elements of a catalog that match a condition, in the order of the catalog;
    /// only those that match it, when there is one. A marked element is among them. A page of
    /// them is answered when an offset or a limit is given: the rows from the offset, at most
    /// the limit.
    /// </summary>
    /// <param name="condition">The condition of the elements, over the stored standard attributes and the requisites.</param>
    /// <param name="offset">How many rows are left out before the first one answered.</param>
    /// <param name="limit">How many rows are answered at most; null answers every row.</param>
    /// <exception cref="ArgumentOutOfRangeException">The offset or the limit is negative.</exception>
    public SqlStatement Select<T>(Expression<Func<T, bool>>? condition = null, int offset = 0, int? limit = null)
        where T : CatalogElement
    {
        var catalog = _model.GetCatalog(typeof(T));
        var sql = new SqlText();
        sql.Append($"SELECT {SelectedColumns(catalog)}\nFROM {catalog.QuotedTableName}");
        if (condition is not null)
        {
            sql.Append("\nWHERE ");
            FilterTranslator.Append(sql, catalog, condition);
        }

        sql.Append($"\nORDER BY {Order(catalog)}");
        Page(sql, offset, limit);
        return sql.Build();
    }

    /// <summary>
    /// The elements and groups directly under a parent, in the order of the catalog; without a
    /// parent, those of the root. Only those that match a condition, when there is one. A page
    /// of them is answered when an offset or a limit is given: the rows from the offset, at
    /// most the limit.
    /// </summary>
    /// <param name="parent">The parent of the elements and groups; null for the root.</param>
    /// <param name="condition">The condition of the elements and groups, over the stored standard attributes and the requisites.</param>
    /// <param name="offset">How many rows are left out before the first one answered.</param>
    /// <param name="limit">How many rows are answered at most; null answers every row.</param>
    /// <exception cref="InvalidOperationException">The catalog is not hierarchical.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The offset or the limit is negative.</exception>
    public SqlStatement SelectByParent<T>(
        Guid? parent = null,
        Expression<Func<T, bool>>? condition = null,
        int offset = 0,
        int? limit = null)
        where T : CatalogElement
    {
        var catalog = Hierarchical(typeof(T), nameof(SelectByParent));
        var sql = new SqlText();
        sql.Append($"SELECT {SelectedColumns(catalog)}\nFROM {catalog.QuotedTableName}\nWHERE ");
        sql.Append(parent is null ? "\"parent\" IS NULL" : $"\"parent\" = {sql.Param(parent)}");
        if (condition is not null)
        {
            sql.Append(" AND ");
            FilterTranslator.Append(sql, catalog, condition);
        }

        sql.Append($"\nORDER BY {Order(catalog)}");
        Page(sql, offset, limit);
        return sql.Build();
    }

    /// <summary>
    /// The elements and groups of one owner, in the order of the catalog. Only those that match
    /// a condition, when there is one. A page of them is answered when an offset or a limit is
    /// given: the rows from the offset, at most the limit.
    /// </summary>
    /// <param name="owner">The owner of the elements and groups.</param>
    /// <param name="condition">The condition of the elements and groups, over the stored standard attributes and the requisites.</param>
    /// <param name="offset">How many rows are left out before the first one answered.</param>
    /// <param name="limit">How many rows are answered at most; null answers every row.</param>
    /// <exception cref="InvalidOperationException">The catalog has no owner.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The offset or the limit is negative.</exception>
    public SqlStatement SelectByOwner<T>(Guid owner, Expression<Func<T, bool>>? condition = null, int offset = 0, int? limit = null)
        where T : CatalogElement
    {
        var catalog = Owned(typeof(T), nameof(SelectByOwner));
        var sql = new SqlText();
        sql.Append($"SELECT {SelectedColumns(catalog)}\nFROM {catalog.QuotedTableName}\nWHERE \"owner\" = {sql.Param(owner)}");
        if (condition is not null)
        {
            sql.Append(" AND ");
            FilterTranslator.Append(sql, catalog, condition);
        }

        sql.Append($"\nORDER BY {Order(catalog)}");
        Page(sql, offset, limit);
        return sql.Build();
    }

    /// <summary>
    /// Every element and group under a parent, on every level, without the parent itself; in the
    /// order of the catalog, in depth first, so that a parent comes before its children. Without
    /// a parent, everything in the catalog, and the elements of the root come first. A condition
    /// selects the rows that are answered; the traversal goes through the whole tree, so an
    /// element is answered under a parent that does not match it. A page is cut from the rows
    /// answered, in the order of the tree, and the traversal goes through the whole tree all the
    /// same.
    /// </summary>
    /// <param name="parent">The parent of the elements and groups; null for the root.</param>
    /// <param name="condition">The condition of the elements and groups, over the stored standard attributes and the requisites.</param>
    /// <param name="offset">How many rows are left out before the first one answered.</param>
    /// <param name="limit">How many rows are answered at most; null answers every row.</param>
    /// <exception cref="InvalidOperationException">The catalog is not hierarchical.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The offset or the limit is negative.</exception>
    public SqlStatement SelectInHierarchy<T>(
        Guid? parent = null,
        Expression<Func<T, bool>>? condition = null,
        int offset = 0,
        int? limit = null)
        where T : CatalogElement
    {
        var catalog = Hierarchical(typeof(T), nameof(SelectInHierarchy));
        var table = catalog.QuotedTableName;
        var columns = QuoteColumns(catalog.Columns);
        var qualified = string.Join(", ", catalog.Columns.Select(column => $"{Naming.Quote("element")}.{Naming.Quote(column)}"));
        var path = Path(catalog);

        var sql = new SqlText();
        sql.Append($"WITH RECURSIVE \"tree\" AS (\n    SELECT {SelectedColumns(catalog)}, {path.Base} AS \"path\"\n    FROM {table}\n    WHERE ");
        sql.Append(parent is null ? "\"parent\" IS NULL" : $"\"parent\" = {sql.Param(parent)}");

        sql.Append($"\n    UNION ALL\n    SELECT {qualified}, (\"element\".\"xmin\"::text)::bigint, \"tree\".\"path\" || {path.Step}\n    FROM {table} \"element\"\n")
            .Append($"        JOIN \"tree\" ON \"element\".\"parent\" = \"tree\".\"id\"\n){Visited}")
            .Append($"SELECT {columns}, \"version\"\nFROM \"tree\"\nWHERE NOT \"visited\"");
        if (condition is not null)
        {
            sql.Append(" AND ");
            FilterTranslator.Append(sql, catalog, condition);
        }

        sql.Append("\nORDER BY \"path\"");
        Page(sql, offset, limit);
        return sql.Build();
    }

    // The page of a reader: the rows from the offset, at most the limit. A clause stands for what
    // is given alone, so a reader without a page is the statement it was, and the first page carries no offset.
    private static void Page(SqlText sql, int offset, int? limit)
    {
        if (offset < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(offset), offset, "The offset of a page cannot be negative.");
        }

        if (limit is < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(limit), limit, "The limit of a page cannot be negative.");
        }

        if (limit is not null)
        {
            sql.Append($"\nLIMIT {sql.Param(limit)}");
        }

        if (offset != 0)
        {
            sql.Append($"\nOFFSET {sql.Param(offset)}");
        }
    }

    // The path orders the tree in depth first: a child follows its parent, and siblings follow the order of the catalog.
    private static (string Base, string Step) Path(CatalogDefinition catalog)
    {
        var keys = new List<string>();
        var steps = new List<string>();
        if (catalog.HasCode)
        {
            // A row without a code, which only a group can be, comes first: it sorts as if its code were empty.
            var code = catalog.HasGroups ? "COALESCE(\"code\", '')" : "\"code\"";
            keys.Add(code);
            steps.Add(code.Replace("\"code\"", "\"element\".\"code\"", StringComparison.Ordinal));
            if (catalog.HasGroups && catalog.HasDescription)
            {
                keys.Add("\"description\"");
                steps.Add("\"element\".\"description\"");
            }
        }
        else if (catalog.HasDescription)
        {
            keys.Add("\"description\"");
            steps.Add("\"element\".\"description\"");
        }

        keys.Add("\"id\"::text");
        steps.Add("\"element\".\"id\"::text");
        return ($"ARRAY[{string.Join(", ", keys)}]", $"ARRAY[{string.Join(", ", steps)}]");
    }

    /// <summary>
    /// Inserts an element. Its parent and its owner are checked by the statement itself: nothing
    /// is written, and no row is answered, when the parent is missing, is no group where only a
    /// group can stand above, is of another owner, is the element itself or below it, or when the
    /// owner is missing. An element is never inserted marked, and its tenant is that of the
    /// transaction. The statement answers the version of the new row.
    /// </summary>
    internal SqlStatement Insert(CatalogDefinition catalog, CatalogElement element)
    {
        var sql = new SqlText();
        var parameters = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var column in catalog.Columns)
        {
            if (column != "deletion_mark")
            {
                parameters.Add(column, sql.Param(Stored(catalog, element, column)));
            }
        }

        var columns = WithTenant(catalog.Columns);
        var values = string.Join(", ", columns.Select(Value));
        var insert = $"INSERT INTO {catalog.QuotedTableName} ({QuoteColumns(columns)})";
        var checks = ReferenceChecks(catalog, element, parameters);
        if (checks.Count == 0)
        {
            sql.Append($"{insert}\nVALUES\n    ({values})\nRETURNING {RowVersion}");
            return sql.Build();
        }

        if (NeedsAncestors(catalog, element))
        {
            sql.Append(Above(catalog, parameters["parent"]));
        }

        sql.Append($"{insert}\nSELECT {values}\nWHERE {string.Join("\n  AND ", checks)}\nRETURNING {RowVersion}");
        return sql.Build();

        // The tenant comes from the transaction as the mark comes from the statement; every other column is a parameter.
        string Value(string column)
        {
            if (_tenancy is not null && column == _tenancy.ColumnName)
            {
                return _tenancy.Value;
            }

            return column == "deletion_mark" ? "false" : parameters[column];
        }
    }

    /// <summary>
    /// Updates a stored element: its code, its description, its parent, its owner and its
    /// requisites. Its kind and its deletion mark stay. No row is answered when the element is
    /// not the version it was read as, when its kind would change, when the owner of an element
    /// with elements or groups of another owner under it would change, or for the reasons an
    /// insert answers none. The statement answers the version of the written row.
    /// </summary>
    /// <exception cref="NotSupportedException">The catalog stores nothing an update could change.</exception>
    internal SqlStatement Update(CatalogDefinition catalog, CatalogElement element)
    {
        var set = catalog.Columns.Where(column => column != "id" && column != "is_group" && column != "deletion_mark").ToList();
        if (set.Count == 0)
        {
            throw new NotSupportedException(
                $"The catalog '{catalog.Name}' stores no code, no description, no parent, no owner and no requisite: "
                + "an element of it has nothing to update.");
        }

        var sql = new SqlText();
        var parameters = new Dictionary<string, string>(StringComparer.Ordinal);
        var assignments = new List<string>();
        foreach (var column in set)
        {
            var parameter = sql.Param(Stored(catalog, element, column));
            parameters.Add(column, parameter);
            assignments.Add($"{Naming.Quote(column)} = {parameter}");
        }

        parameters.Add("id", sql.Param(element.Id));
        var conditions = new List<string> { $"\"stored\".\"id\" = {parameters["id"]}" };
        // An update writes the element as it was read: the row is written only while it is still of that version.
        conditions.Add($"{StoredVersion} = {sql.Param(element.Version)}");
        if (catalog.HasGroups)
        {
            // The kind of a stored element cannot change: a group stays a group, an element an element.
            conditions.Add($"\"stored\".\"is_group\" = {sql.Param(element.IsGroup)}");
        }

        conditions.AddRange(ReferenceChecks(catalog, element, parameters));
        if (catalog.IsOwned && catalog.IsHierarchical)
        {
            // What is under the element keeps its owner: under a parent of another owner it could not be written.
            conditions.Add(
                $"NOT EXISTS (SELECT 1 FROM {catalog.QuotedTableName} WHERE \"parent\" = {parameters["id"]} AND \"owner\" IS DISTINCT FROM {parameters["owner"]})");
        }

        if (NeedsAncestors(catalog, element))
        {
            sql.Append(Above(catalog, parameters["parent"]));
        }

        sql.Append($"UPDATE {catalog.QuotedTableName} AS \"stored\"\nSET {string.Join(", ", assignments)}\nWHERE {string.Join("\n  AND ", conditions)}\nRETURNING {RowVersion}");
        return sql.Build();
    }

    /// <summary>The value a column of its table stores for an element.</summary>
    private static object? Stored(CatalogDefinition catalog, CatalogElement element, string column) => column switch
    {
        "id" => element.Id,
        "code" => element.Code,
        "description" => element.Description,
        "parent" => element.Parent,
        "is_group" => element.IsGroup,
        "owner" => element.Owner,
        "deletion_mark" => element.DeletionMark,
        _ => catalog.Requisites.First(field => field.ColumnName == column).Property.GetValue(element),
    };

    /// <summary>Whether a write has to look at the ancestors of the new parent of an element.</summary>
    private static bool NeedsAncestors(CatalogDefinition catalog, CatalogElement element) =>
        catalog.IsHierarchical && element.Parent is not null;

    /// <summary>
    /// The conditions of a write that check the parent and the owner of an element: they stand in
    /// the statement itself, so nothing is written when one of them fails. In an owned catalog a
    /// parent has the owner of the element.
    /// </summary>
    private static List<string> ReferenceChecks(CatalogDefinition catalog, CatalogElement element, IReadOnlyDictionary<string, string> parameters)
    {
        var checks = new List<string>();
        var table = catalog.QuotedTableName;
        if (NeedsAncestors(catalog, element))
        {
            var parent = parameters["parent"];
            var owner = catalog.IsOwned ? $" AND \"owner\" = {parameters["owner"]}" : string.Empty;
            checks.Add(catalog.HasGroups
                ? $"EXISTS (SELECT 1 FROM {table} WHERE \"id\" = {parent} AND \"is_group\"{owner})"
                : $"EXISTS (SELECT 1 FROM {table} WHERE \"id\" = {parent}{owner})");
            checks.Add($"NOT EXISTS (SELECT 1 FROM \"above\" WHERE \"id\" = {parameters["id"]})");
        }

        if (catalog.IsOwned)
        {
            checks.Add($"EXISTS (SELECT 1 FROM {catalog.Owner!.QuotedTableName} WHERE \"id\" = {parameters["owner"]})");
        }

        return checks;
    }

    // The ancestors of a parent, the parent first: an element is neither its own parent nor below itself.
    private static string Above(CatalogDefinition catalog, string parent) =>
        $"WITH RECURSIVE \"above\" AS (\n    SELECT \"id\", \"parent\" FROM {catalog.QuotedTableName} WHERE \"id\" = {parent}\n"
        + $"    UNION ALL\n    SELECT \"element\".\"id\", \"element\".\"parent\" FROM {catalog.QuotedTableName} \"element\"\n"
        + $"        JOIN \"above\" ON \"element\".\"id\" = \"above\".\"parent\"\n){Visited}";

    /// <summary>
    /// Deletes an element with nothing under it: in a hierarchy, an element with elements or
    /// groups under it answers no row, as in 1C:Enterprise. The elements of the catalogs it owns
    /// go with an owner, by <see cref="DeleteOwned"/>. A version other than zero makes the
    /// statement answer no row when the stored element is not of it.
    /// </summary>
    internal SqlStatement Delete(CatalogDefinition catalog, Guid id, long version = 0)
    {
        var sql = new SqlText();
        var table = catalog.QuotedTableName;
        var parameter = sql.Param(id);
        sql.Append($"DELETE FROM {table} WHERE \"id\" = {parameter}{OfVersion(sql, version)}");
        if (catalog.IsHierarchical)
        {
            sql.Append($"\n    AND NOT EXISTS (SELECT 1 FROM {table} \"child\" WHERE \"child\".\"parent\" = {parameter})");
        }

        return sql.Build();
    }

    /// <summary>
    /// Deletes the elements of every catalog the catalog owns, of those they own, and so on: an
    /// owner takes them with it. One statement per catalog. The element has nothing under it
    /// when these run, as the delete answered a row, so its id alone is the source.
    /// </summary>
    internal IReadOnlyList<SqlStatement> DeleteOwned(CatalogDefinition catalog, Guid id) =>
        OwnedUnder(catalog).Select(owned =>
        {
            var sql = new SqlText();
            sql.Append($"DELETE FROM {owned.QuotedTableName} WHERE {OwnedBy(owned, catalog, IdsOf(catalog, sql.Param(id), wholeTree: false))}");
            return sql.Build();
        }).ToList();

    /// <summary>
    /// Sets or clears the deletion mark of an element, of everything under it in a hierarchy, and
    /// of the elements of the catalogs owned by the element and by everything under it, and of
    /// those they own. The first statement answers no row when the element is not stored, or
    /// when a version other than zero is given and the stored element is not of it.
    /// </summary>
    internal IReadOnlyList<SqlStatement> SetDeletionMark(CatalogDefinition catalog, Guid id, bool mark, long version = 0)
    {
        var statements = new List<SqlStatement>
        {
            Mark(
                catalog,
                sql => $"SELECT \"id\" FROM {catalog.QuotedTableName} WHERE \"id\" = {sql.Param(id)}{OfVersion(sql, version)}",
                mark),
        };

        // Everything under the element gets the mark, and so do the elements of the catalogs it owns.
        statements.AddRange(OwnedUnder(catalog).Select(owned =>
            Mark(owned, sql => $"SELECT \"id\" FROM {owned.QuotedTableName} WHERE {OwnedBy(owned, catalog, IdsOf(catalog, sql.Param(id), wholeTree: true))}", mark)));
        return statements;
    }

    // The condition of the version of a row, when one is given: zero is no version.
    private static string OfVersion(SqlText sql, long version) => version == 0 ? string.Empty : $" AND {RowVersion} = {sql.Param(version)}";

    // Marks the elements of a select of ids and, in a hierarchy, everything under them.
    private static SqlStatement Mark(CatalogDefinition catalog, Func<SqlText, string> ids, bool mark)
    {
        var sql = new SqlText();
        var table = catalog.QuotedTableName;
        var selected = ids(sql);
        if (!catalog.IsHierarchical)
        {
            sql.Append($"UPDATE {table} SET \"deletion_mark\" = {sql.Param(mark)}\nWHERE \"id\" IN {Nested(selected, 1)}");
            return sql.Build();
        }

        sql.Append($"WITH RECURSIVE \"tree\" AS (\n    {selected}\n    UNION ALL\n")
            .Append($"    SELECT \"element\".\"id\" FROM {table} \"element\" JOIN \"tree\" ON \"element\".\"parent\" = \"tree\".\"id\"\n){Visited}")
            .Append($"UPDATE {table} SET \"deletion_mark\" = {sql.Param(mark)}\nWHERE \"id\" IN (SELECT \"id\" FROM \"tree\" WHERE NOT \"visited\")");
        return sql.Build();
    }

    /// <summary>
    /// The catalogs a catalog owns, and those they own, and so on: the deepest first, as a
    /// delete needs them, before the elements that own theirs are gone.
    /// </summary>
    private IEnumerable<CatalogDefinition> OwnedUnder(CatalogDefinition catalog) =>
        _model.Catalogs.Where(candidate => candidate.Owner == catalog)
            .SelectMany(owned => OwnedUnder(owned).Append(owned));

    /// <summary>
    /// The condition that an element of <paramref name="owned"/> is owned, from
    /// <paramref name="root"/> down, by one of the elements of a source: the element a cascade
    /// starts from, or it and everything under it.
    /// </summary>
    private static string OwnedBy(CatalogDefinition owned, CatalogDefinition root, (string Sql, bool One) source)
    {
        // The catalogs between the root and the owner of the catalog, the owner of the catalog first.
        var owners = new List<CatalogDefinition>();
        for (var above = owned.Owner!; above != root; above = above.Owner!)
        {
            owners.Add(above);
        }

        string? ids = null;
        for (var index = owners.Count - 1; index >= 0; index--)
        {
            ids = $"SELECT \"id\" FROM {owners[index].QuotedTableName} WHERE {Owned(ids)}";
        }

        return Owned(ids);

        // The elements owned by the ids of the level above: by the source when there is none.
        string Owned(string? above) => above is null
            ? source.One ? $"\"owner\" = {source.Sql}" : $"\"owner\" IN {Nested(source.Sql, 1)}"
            : $"\"owner\" IN {Nested(above, 1)}";
    }

    /// <summary>
    /// The ids of a catalog a cascade starts from: the element alone, which a delete needs, as
    /// the element is gone by then; or the element and everything under it, which a mark needs.
    /// </summary>
    private static (string Sql, bool One) IdsOf(CatalogDefinition root, string id, bool wholeTree)
    {
        if (!wholeTree || !root.IsHierarchical)
        {
            return (id, true);
        }

        var table = root.QuotedTableName;
        return (
            $"WITH RECURSIVE \"owners\" AS (\n    SELECT \"id\" FROM {table} WHERE \"id\" = {id}\n"
            + $"    UNION ALL\n    SELECT \"element\".\"id\" FROM {table} \"element\" JOIN \"owners\" ON \"element\".\"parent\" = \"owners\".\"id\"\n){Visited}"
            + $"SELECT \"id\" FROM \"owners\" WHERE NOT \"visited\"",
            false);
    }

    // A select as the only item in parentheses, each of its lines indented by the level it sits at.
    private static string Nested(string select, int level)
    {
        var indent = new string(' ', level * 4);
        return $"(\n{indent}{select.Replace("\n", "\n" + indent)}\n{new string(' ', (level - 1) * 4)})";
    }

    /// <summary>
    /// What made an insert or an update of an element answer no row: whether the element is
    /// stored and of what kind and version, whether its parent and its owner exist and can stand
    /// above it, and whether what is under it is of the owner the element would have.
    /// </summary>
    internal SqlStatement Refusals(CatalogDefinition catalog, CatalogElement element)
    {
        var sql = new SqlText();
        var table = catalog.QuotedTableName;
        var id = sql.Param(element.Id);
        var version = sql.Param(element.Version);
        var parent = NeedsAncestors(catalog, element) ? sql.Param(element.Parent) : null;
        var owner = catalog.IsOwned ? sql.Param(element.Owner) : null;
        var columns = new List<string>
        {
            $"EXISTS (SELECT 1 FROM {table} WHERE \"id\" = {id}) AS \"stored\"",
            $"EXISTS (SELECT 1 FROM {table} WHERE \"id\" = {id} AND {RowVersion} = {version}) AS \"unchanged\"",
        };
        if (catalog.HasGroups)
        {
            columns.Add($"COALESCE((SELECT \"is_group\" FROM {table} WHERE \"id\" = {id}), false) AS \"stored_is_group\"");
        }

        if (parent is not null)
        {
            columns.Add($"EXISTS (SELECT 1 FROM {table} WHERE \"id\" = {parent}) AS \"parent_exists\"");
            if (catalog.HasGroups)
            {
                columns.Add($"COALESCE((SELECT \"is_group\" FROM {table} WHERE \"id\" = {parent}), false) AS \"parent_is_group\"");
            }

            if (owner is not null)
            {
                columns.Add($"EXISTS (SELECT 1 FROM {table} WHERE \"id\" = {parent} AND \"owner\" = {owner}) AS \"parent_owner\"");
            }

            columns.Add($"EXISTS ({Above(catalog, parent).TrimEnd()} SELECT 1 FROM \"above\" WHERE \"id\" = {id}) AS \"cycle\"");
        }

        if (owner is not null)
        {
            columns.Add($"EXISTS (SELECT 1 FROM {catalog.Owner!.QuotedTableName} WHERE \"id\" = {owner}) AS \"owner_exists\"");
            if (catalog.IsHierarchical)
            {
                columns.Add(
                    $"EXISTS (SELECT 1 FROM {table} WHERE \"parent\" = {id} AND \"owner\" IS DISTINCT FROM {owner}) AS \"children_of_another_owner\"");
            }
        }

        sql.Append("SELECT ").Append(string.Join(", ", columns));
        return sql.Build();
    }

    /// <summary>
    /// What made a delete or a mark by id answer no row: whether the element is stored, whether
    /// it is still of the version given, and whether it has children.
    /// </summary>
    internal SqlStatement RowRefusals(CatalogDefinition catalog, Guid id, long version = 0)
    {
        var sql = new SqlText();
        var table = catalog.QuotedTableName;
        var parameter = sql.Param(id);
        var columns = new List<string> { $"EXISTS (SELECT 1 FROM {table} WHERE \"id\" = {parameter}) AS \"stored\"" };
        if (version != 0)
        {
            columns.Add($"EXISTS (SELECT 1 FROM {table} WHERE \"id\" = {parameter} AND {RowVersion} = {sql.Param(version)}) AS \"unchanged\"");
        }

        if (catalog.IsHierarchical)
        {
            columns.Add($"EXISTS (SELECT 1 FROM {table} \"child\" WHERE \"child\".\"parent\" = {parameter}) AS \"has_children\"");
        }

        sql.Append("SELECT ").Append(string.Join(", ", columns));
        return sql.Build();
    }

    /// <summary>
    /// Whether a scope given to a search is one the catalog stores: an owner for an owned
    /// catalog, a parent for a hierarchical one.
    /// </summary>
    private static void CheckScope(CatalogDefinition catalog, Guid? owner, Guid? parent)
    {
        if (owner is not null && !catalog.IsOwned)
        {
            throw new InvalidOperationException($"The catalog '{catalog.Name}' has no owner: its elements cannot be found by one.");
        }

        if (parent is not null && !catalog.IsHierarchical)
        {
            throw new InvalidOperationException($"The catalog '{catalog.Name}' is not hierarchical: its elements have no parent.");
        }
    }

    private CatalogDefinition Hierarchical(Type elementType, string operation)
    {
        var catalog = _model.GetCatalog(elementType);
        if (!catalog.IsHierarchical)
        {
            throw new InvalidOperationException(
                $"'{elementType.FullName}' is not hierarchical, so it has no parents: {operation} needs a hierarchical catalog.");
        }

        return catalog;
    }

    private CatalogDefinition Owned(Type elementType, string operation)
    {
        var catalog = _model.GetCatalog(elementType);
        if (!catalog.IsOwned)
        {
            throw new InvalidOperationException($"'{elementType.FullName}' has no owner: {operation} needs an owned catalog.");
        }

        return catalog;
    }

    // The order of the rows of a catalog: by code, else by description, else by id; the id ends a tie.
    // A row without a code, which only a group can be, comes first, by its description: it sorts as if its code were empty.
    private static string Order(CatalogDefinition catalog)
    {
        if (!catalog.HasCode)
        {
            return catalog.HasDescription ? "\"description\", \"id\"" : "\"id\"";
        }

        if (catalog.HasGroups)
        {
            return $"COALESCE(\"code\", ''){(catalog.HasDescription ? ", \"description\"" : string.Empty)}, \"id\"";
        }

        return "\"code\", \"id\"";
    }
}
