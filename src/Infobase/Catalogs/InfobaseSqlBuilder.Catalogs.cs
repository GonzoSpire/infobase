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

    // The cycle clause of the walk of a set: a row of the walk is told by the element of the set and by its ancestor,
    // and PostgreSQL 18 compares the columns of the clause as one record.
    private const string VisitedByElement = " CYCLE \"id\", \"ancestor\" SET \"visited\" TO true DEFAULT false USING \"trail\"\n";

    // How the walk of a set reads the parent of an element: the one the set gives it, a null at the root included, else the stored one.
    private const string ParentAsLeft = "CASE WHEN \"written\".\"id\" IS NULL THEN \"element\".\"parent\" ELSE \"written\".\"parent\" END";

    // A set is written as a whole or not at all: every write of a set stands on this, so that no error of the database aborts the transaction of the caller.
    private const string AllOrNothing = "(SELECT bool_and(\"ok\") FROM \"checked\")";

    // The empty reference names no element, and passes a check as a NULL does.
    private const string EmptyReference = "'00000000-0000-0000-0000-000000000000'::uuid";

    /// <summary>One column of the rows of a set: its name, the type of the elements of its array and the value of every row.</summary>
    private sealed record SetColumn(string Name, Type ElementType, object?[] Values);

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

            if (catalog.HasPredefined)
            {
                sql.AppendLine(CreatePredefinedIndex(catalog));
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

        // The column stands on every table of a catalog, empty where the catalog declares no predefined element: a declaration can come later, and nothing alters a table.
        columns.Add("    \"predefined\" text");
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

    // The name of a predefined element tells a stored one from a declaration, so no two share one. The rows without a name,
    // which are all the others, stay out of the index. The suffix is short on purpose: with a name of 53 characters the name
    // of the index is 63 bytes, the most PostgreSQL gives an identifier.
    // The index stands on the catalogs that declare predefined elements alone, where the column is named: on a table made
    // before the column, which nothing alters, an index on it would refuse the script, for every catalog of a store made before.
    private string CreatePredefinedIndex(CatalogDefinition catalog) =>
        $"CREATE UNIQUE INDEX IF NOT EXISTS {Naming.Quote("ux_" + catalog.Name + "_predef")} ON {catalog.QuotedTableName} ({QuoteColumns(WithTenant(["predefined"]))}) WHERE \"predefined\" IS NOT NULL;";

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
    /// The predefined element of a catalog with the name, with every column the catalog stores;
    /// no row when it is not stored. The index of the names makes it one row at the most.
    /// </summary>
    /// <param name="name">The name of the predefined element: the name of the property that declares it.</param>
    /// <exception cref="InvalidOperationException">The catalog declares no predefined element of the name.</exception>
    public SqlStatement GetPredefined<T>(string name)
        where T : CatalogElement
    {
        var catalog = _model.GetCatalog(typeof(T));
        if (catalog.Predefined.All(declared => declared.Name != name))
        {
            // A name the class does not declare is a name misspelled, or one the class let go: the database is not asked for it.
            throw new InvalidOperationException(
                catalog.HasPredefined
                    ? $"The catalog '{catalog.Name}' has no predefined element named '{name}': its predefined elements are {Named(catalog.Predefined)}."
                    : $"The catalog '{catalog.Name}' has no predefined elements: declare them in '{catalog.ElementType.FullName}' with [Predefined].");
        }

        var sql = new SqlText();
        sql.Append($"SELECT {SelectedColumns(catalog)}\nFROM {catalog.QuotedTableName}\nWHERE \"predefined\" = {sql.Param(name)}");
        return sql.Build();
    }

    // The names of the predefined elements of a catalog, as a sentence lists them: 'Eur' and 'Usd'.
    private static string Named(IReadOnlyList<PredefinedElement> declared) =>
        declared.Count == 1 ? $"'{declared[0].Name}'"
        : $"{string.Join(", ", declared.Take(declared.Count - 1).Select(element => $"'{element.Name}'"))} and '{declared[^1].Name}'";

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
        where T : CatalogElement =>
        Query(_model.GetCatalog(typeof(T)), condition is null ? [] : [condition], [], offset, limit);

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

    /// <summary>
    /// The statement of a query over the elements of a catalog: its conditions joined by AND,
    /// then its order, the keys it names with the id ending them, or the order of the catalog
    /// when it names none, then its page. A query without a key and with one condition is the
    /// statement of <c>Select</c>.
    /// </summary>
    internal SqlStatement Query(
        CatalogDefinition catalog,
        IReadOnlyList<LambdaExpression> conditions,
        IReadOnlyList<(LambdaExpression Key, bool Descending)> keys,
        int offset = 0,
        int? limit = null)
    {
        var sql = new SqlText();
        sql.Append($"SELECT {SelectedColumns(catalog)}\nFROM {catalog.QuotedTableName}");
        AppendConditions(sql, catalog, conditions);
        sql.Append($"\nORDER BY {(keys.Count > 0 ? OrderOf(catalog, keys) : Order(catalog))}");
        Page(sql, offset, limit);
        return sql.Build();
    }

    /// <summary>
    /// The statement that counts the elements of a catalog its conditions match: the count of a
    /// query, which the keys and the page of the query do not reach.
    /// </summary>
    internal SqlStatement Count(CatalogDefinition catalog, IReadOnlyList<LambdaExpression> conditions)
    {
        var sql = new SqlText();
        sql.Append($"SELECT count(*)\nFROM {catalog.QuotedTableName}");
        AppendConditions(sql, catalog, conditions);
        return sql.Build();
    }

    // The conditions of a query after WHERE, joined by AND: each compound one is parenthesized as a
    // whole, so that an OR inside it does not reach past the AND. The first stands alone, as the
    // condition of a reader does.
    private static void AppendConditions(SqlText sql, CatalogDefinition catalog, IReadOnlyList<LambdaExpression> conditions)
    {
        for (var index = 0; index < conditions.Count; index++)
        {
            sql.Append(index == 0 ? "\nWHERE " : " AND ");
            FilterTranslator.Append(sql, catalog, conditions[index]);
        }
    }

    // The order of a query by the keys it names. The id ends it, as it ends the order of the catalog: the
    // order is total, so no tie repeats or loses a row between two pages.
    private static string OrderOf(CatalogDefinition catalog, IReadOnlyList<(LambdaExpression Key, bool Descending)> keys)
    {
        var columns = keys.Select(key => FilterTranslator.OrderColumn(catalog, key.Key) + (key.Descending ? " DESC" : string.Empty)).ToList();
        if (columns[^1] != "\"id\"")
        {
            columns.Add("\"id\"");
        }

        return string.Join(", ", columns);
    }

    /// <summary>
    /// Refuses a negative offset or limit of a page before anything else happens: a reader when it
    /// is called, and a query at the call of its <c>Page</c>.
    /// </summary>
    internal static void CheckPage(int offset, int? limit)
    {
        if (offset < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(offset), offset, "The offset of a page cannot be negative.");
        }

        if (limit is < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(limit), limit, "The limit of a page cannot be negative.");
        }
    }

    // The page of a reader: the rows from the offset, at most the limit. A clause stands for what
    // is given alone, so a reader without a page is the statement it was, and the first page carries no offset.
    private static void Page(SqlText sql, int offset, int? limit)
    {
        CheckPage(offset, limit);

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
    /// transaction. The name of a predefined element comes from the element: a write of the
    /// predefined elements alone gives it one, and every other write leaves it out. The statement
    /// answers the version of the new row.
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
        checks.AddRange(RequisiteChecks(catalog, field => parameters[field.ColumnName] + AsUuid));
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
    /// requisites. Its kind, its deletion mark and the name of its predefined element stay. No row
    /// is answered when the element is not the version it was read as, when its kind would change,
    /// when the owner of an element with elements or groups of another owner under it would
    /// change, or for the reasons an insert answers none. The statement answers the version of
    /// the written row.
    /// </summary>
    /// <exception cref="NotSupportedException">The catalog stores nothing an update could change.</exception>
    internal SqlStatement Update(CatalogDefinition catalog, CatalogElement element)
    {
        var set = catalog.Columns.Where(column => column != "id" && column != "is_group" && column != "deletion_mark" && column != "predefined").ToList();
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
        conditions.AddRange(RequisiteChecks(catalog, field => parameters[field.ColumnName] + AsUuid));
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

    /// <summary>
    /// The value a column takes for an element: a column of its table, or the version the
    /// element was read with, which the rows of an update carry.
    /// </summary>
    private static object? Stored(CatalogDefinition catalog, CatalogElement element, string column) => column switch
    {
        "id" => element.Id,
        "code" => element.Code,
        "description" => element.Description,
        "parent" => element.Parent,
        "is_group" => element.IsGroup,
        "owner" => element.Owner,
        "deletion_mark" => element.DeletionMark,
        "predefined" => element.Predefined,
        "version" => element.Version,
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
        if (NeedsAncestors(catalog, element))
        {
            checks.Add(ParentIsStored(catalog, parameters["parent"], catalog.IsOwned ? parameters["owner"] : null));
            checks.Add($"NOT EXISTS (SELECT 1 FROM \"above\" WHERE \"id\" = {parameters["id"]})");
        }

        if (catalog.IsOwned)
        {
            checks.Add($"EXISTS (SELECT 1 FROM {catalog.Owner!.QuotedTableName} WHERE \"id\" = {parameters["owner"]})");
        }

        return checks;
    }

    /// <summary>
    /// The conditions that a requisite which is a reference names a stored element of its catalog.
    /// They stand in the statement where the store checks references, as the checks of the parent
    /// and the owner do. NULL and the empty reference name no element, and pass.
    /// </summary>
    /// <param name="catalog">The catalog of the element.</param>
    /// <param name="value">The SQL of the value of a requisite in the statement: a parameter, or a column of the rows of a set.</param>
    private IEnumerable<string> RequisiteChecks(CatalogDefinition catalog, Func<CatalogField, string> value)
    {
        if (!_checkReferences)
        {
            return [];
        }

        return ReferencesOf(catalog).Select(field => RequisiteIsStored(field, value(field)));
    }

    // The requisites of a catalog which are references, in the order of the element class.
    private static IEnumerable<CatalogField> ReferencesOf(CatalogDefinition catalog) =>
        catalog.Requisites.Where(field => field.Reference is not null);

    // The value of a requisite in the rows of a set.
    private static string OfSet(CatalogField field) => $"\"set\".{field.QuotedColumnName}";

    // What gives a parameter the type of an id: a parameter whose value is NULL has no type of its own, and PostgreSQL cannot tell it from a test for NULL.
    private const string AsUuid = "::uuid";

    // Whether a value names a stored element of the catalog a requisite refers to, or no element at all: NULL and the empty reference pass.
    private string RequisiteIsStored(CatalogField field, string value)
    {
        var noValue = Nullable.GetUnderlyingType(field.ClrType) is not null ? $"{value} IS NULL OR " : string.Empty;
        return $"({noValue}{value} = {EmptyReference} OR EXISTS (SELECT 1 FROM {_model.GetCatalog(field.Reference!).QuotedTableName} WHERE \"id\" = {value}))";
    }

    // The flags that say whether each requisite which is a reference names a stored element, one per requisite, where the store checks references.
    private void AddReferenceFlags(List<string> flags, CatalogDefinition catalog, Func<CatalogField, string> value)
    {
        if (!_checkReferences)
        {
            return;
        }

        foreach (var field in ReferencesOf(catalog))
        {
            flags.Add($"{RequisiteIsStored(field, value(field))} AS \"{field.ColumnName}_exists\"");
        }
    }

    // The parent of an element is a stored row, a group where only a group can stand above, and in an owned catalog has the owner of the element.
    private static string ParentIsStored(CatalogDefinition catalog, string parent, string? owner)
    {
        var table = catalog.QuotedTableName;
        var sameOwner = catalog.IsOwned ? $" AND \"owner\" = {owner}" : string.Empty;
        return catalog.HasGroups
            ? $"EXISTS (SELECT 1 FROM {table} WHERE \"id\" = {parent} AND \"is_group\"{sameOwner})"
            : $"EXISTS (SELECT 1 FROM {table} WHERE \"id\" = {parent}{sameOwner})";
    }

    /// <summary>
    /// Moves an element under another parent, or to the root: the element alone is written, by
    /// its id, and everything under it goes with it without a write of its own. Nothing else of
    /// the element is read or written. No row is written when the element is not the version
    /// given, other than zero, or for the reasons an update answers none that concern the
    /// element and its parent. The statement answers no version: it tells a row written by its count.
    /// </summary>
    /// <exception cref="InvalidOperationException">The catalog is not hierarchical.</exception>
    internal SqlStatement Move(CatalogDefinition catalog, Guid id, Guid? parent, long version = 0)
    {
        catalog = Hierarchical(catalog, nameof(InfobaseSession.MoveAsync));
        var sql = new SqlText();
        string? parentParameter = null;
        if (parent is not null)
        {
            parentParameter = sql.Param(parent);
        }

        var idParameter = sql.Param(id);
        var conditions = new List<string> { $"\"stored\".\"id\" = {idParameter}" };
        if (version != 0)
        {
            // A version other than zero is checked as an update checks it: the row is written only while it is still of that version.
            conditions.Add($"{StoredVersion} = {sql.Param(version)}");
        }

        var set = "NULL";
        if (parentParameter is not null)
        {
            // The element keeps the owner it is stored with: its new parent has that owner.
            set = parentParameter;
            conditions.Add(ParentIsStored(catalog, parentParameter, "\"stored\".\"owner\""));
            conditions.Add($"NOT EXISTS (SELECT 1 FROM \"above\" WHERE \"id\" = {idParameter})");
            sql.Append(Above(catalog, parentParameter));
        }

        sql.Append($"UPDATE {catalog.QuotedTableName} AS \"stored\"\nSET \"parent\" = {set}\nWHERE {string.Join("\n  AND ", conditions)}");
        return sql.Build();
    }

    // The ancestors of a parent, the parent first: an element is neither its own parent nor below itself.
    private static string Above(CatalogDefinition catalog, string parent) =>
        $"WITH RECURSIVE \"above\" AS (\n    SELECT \"id\", \"parent\" FROM {catalog.QuotedTableName} WHERE \"id\" = {parent}\n"
        + $"    UNION ALL\n    SELECT \"element\".\"id\", \"element\".\"parent\" FROM {catalog.QuotedTableName} \"element\"\n"
        + $"        JOIN \"above\" ON \"element\".\"id\" = \"above\".\"parent\"\n){Visited}";

    /// <summary>
    /// Deletes an element with nothing under it: in a hierarchy, an element with elements or
    /// groups under it answers no row, as in 1C:Enterprise. A predefined element answers none,
    /// and so does an element that owns one in the catalogs it owns: the delete would take it
    /// along. The elements of the catalogs it owns go with an owner, by
    /// <see cref="DeleteOwned(CatalogDefinition, Guid)"/>. A version other than zero makes the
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

        if (catalog.HasPredefined)
        {
            sql.Append("\n    AND \"predefined\" IS NULL");
        }

        sql.Append(string.Concat(PredefinedOwned(catalog, parameter).Select(exists => $"\n    AND NOT {Indented(exists, 4)}")));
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
    /// when a version other than zero is given and the stored element is not of it, or when the
    /// mark would reach a predefined element: the element itself, one under it, or one among
    /// the elements of the catalogs it owns. Nothing is marked then.
    /// </summary>
    internal IReadOnlyList<SqlStatement> SetDeletionMark(CatalogDefinition catalog, Guid id, bool mark, long version = 0)
    {
        var statements = new List<SqlStatement>
        {
            Mark(
                catalog,
                (sql, columns) =>
                {
                    var parameter = sql.Param(id);
                    var seed = $"SELECT \"id\"{columns} FROM {catalog.QuotedTableName} WHERE \"id\" = {parameter}{OfVersion(sql, version)}";
                    if (catalog.HasPredefined)
                    {
                        seed += " AND \"predefined\" IS NULL";
                    }

                    // What is under the element gets the mark from this statement, so the tree carries their names; what the catalogs it owns gets it from the statements after, so theirs are looked for here, under the element and everything under it.
                    return seed + string.Concat(OwnedUnder(catalog).Where(owned => owned.HasPredefined).Select(owned =>
                        $"\n      AND NOT {Indented(PredefinedIn(owned, OwnedBy(owned, catalog, IdsOf(catalog, parameter, wholeTree: true))), 6)}"));
                },
                mark,
                guarded: catalog.HasPredefined),
        };

        // Everything under the element gets the mark, and so do the elements of the catalogs it owns.
        statements.AddRange(OwnedUnder(catalog).Select(owned =>
            Mark(owned, (sql, _) => $"SELECT \"id\" FROM {owned.QuotedTableName} WHERE {OwnedBy(owned, catalog, IdsOf(catalog, sql.Param(id), wholeTree: true))}", mark)));
        return statements;
    }

    // The condition of the version of a row, when one is given: zero is no version.
    private static string OfVersion(SqlText sql, long version) => version == 0 ? string.Empty : $" AND {RowVersion} = {sql.Param(version)}";

    // Marks the elements of a select of ids and, in a hierarchy, everything under them. A guarded mark reaches no predefined
    // element: the tree carries their names, and nothing is written when one is among its rows.
    private static SqlStatement Mark(CatalogDefinition catalog, Func<SqlText, string, string> ids, bool mark, bool guarded = false)
    {
        var sql = new SqlText();
        var table = catalog.QuotedTableName;

        // Only the tree carries the names: in a flat catalog the element is the seed alone, which says itself whether it is predefined.
        var column = guarded && catalog.IsHierarchical ? ", \"predefined\"" : string.Empty;
        var selected = ids(sql, column);
        if (!catalog.IsHierarchical)
        {
            sql.Append($"UPDATE {table} SET \"deletion_mark\" = {sql.Param(mark)}\nWHERE \"id\" IN {Nested(selected, 1)}");
            return sql.Build();
        }

        sql.Append($"WITH RECURSIVE \"tree\" AS (\n    {selected}\n    UNION ALL\n")
            .Append($"    SELECT \"element\".\"id\"{column.Replace("\"predefined\"", "\"element\".\"predefined\"", StringComparison.Ordinal)} FROM {table} \"element\" JOIN \"tree\" ON \"element\".\"parent\" = \"tree\".\"id\"\n){Visited}")
            .Append($"UPDATE {table} SET \"deletion_mark\" = {sql.Param(mark)}\nWHERE \"id\" IN (SELECT \"id\" FROM \"tree\" WHERE NOT \"visited\")");
        if (guarded)
        {
            sql.Append("\n  AND NOT EXISTS (SELECT 1 FROM \"tree\" WHERE \"predefined\" IS NOT NULL)");
        }

        return sql.Build();
    }

    // Whether a predefined element is owned by an element, in the catalogs it owns and in those they own: a delete would take it along, and a mark would reach it. An expression over the id given, a parameter or a column of a set.
    private IEnumerable<string> PredefinedOwned(CatalogDefinition catalog, string id) =>
        OwnedUnder(catalog).Where(owned => owned.HasPredefined).Select(owned => PredefinedIn(owned, OwnedBy(owned, catalog, (id, true))));

    // Whether a predefined element is the element given or stands under it, on any level.
    private static string PredefinedUnder(CatalogDefinition catalog, string id) =>
        $"WITH RECURSIVE \"under\" AS (\n    SELECT \"id\", \"predefined\" FROM {catalog.QuotedTableName} WHERE \"id\" = {id}\n"
        + $"    UNION ALL\n    SELECT \"element\".\"id\", \"element\".\"predefined\" FROM {catalog.QuotedTableName} \"element\" JOIN \"under\" ON \"element\".\"parent\" = \"under\".\"id\"\n){Visited}"
        + "SELECT 1 FROM \"under\" WHERE \"predefined\" IS NOT NULL";

    // Whether a catalog holds a predefined element among the rows a condition names.
    private static string PredefinedIn(CatalogDefinition catalog, string rows) =>
        $"EXISTS (SELECT 1 FROM {catalog.QuotedTableName} WHERE {rows} AND \"predefined\" IS NOT NULL)";

    // A condition of several lines under a line that starts at the column given: every line after the first moves right by as much, and what it nests stands under what comes before it.
    private static string Indented(string text, int column) => text.Replace("\n", "\n" + new string(' ', column), StringComparison.Ordinal);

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
            AddParentFlags(columns, catalog, id, parent, owner);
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

        AddReferenceFlags(columns, catalog, field => sql.Param(Stored(catalog, element, field.ColumnName)) + AsUuid);

        sql.Append("SELECT ").Append(string.Join(", ", columns));
        return sql.Build();
    }

    /// <summary>
    /// What refers to an element of the catalog: for every field of a register and of a catalog
    /// which is a reference to it, how many records or elements hold its id in that field. One
    /// row per field that holds at least one of them; nothing refers through the other fields.
    /// In a store that keeps tenants the policy of every table leaves the rows of the other tenants out.
    /// </summary>
    /// <typeparam name="T">Element class of the catalog.</typeparam>
    /// <param name="id">The id of the element.</param>
    public SqlStatement UsedBy<T>(Guid id)
        where T : CatalogElement => UsedBy(_model.GetCatalog<T>(), id);

    private SqlStatement UsedBy(CatalogDefinition catalog, Guid id)
    {
        var sql = new SqlText();
        var parameter = sql.Param(id);
        var element = catalog.ElementType;
        var uses = _model.Registers
            .SelectMany(register => register.Fields.Where(field => field.Reference == element), (register, field) => (Register: true, register.Name, field.PropertyName, Table: register.QuotedTableName, field.ColumnName))
            .Concat(_model.Catalogs.SelectMany(other => other.Requisites.Where(field => field.Reference == element),
                (other, field) => (Register: false, other.Name, field.PropertyName, Table: other.QuotedTableName, field.ColumnName)))
            .ToList();

        // Nothing in the store refers to the catalog: the statement keeps the shape of the answer and says no row.
        var none = $"SELECT false AS \"is_register\", '' AS \"name\", '' AS \"field\", 0::bigint AS \"count\" WHERE false";
        var branches = uses.Count == 0 ? none : string.Join("\n    UNION ALL\n    ", uses.Select(use =>
            $"SELECT {(use.Register ? "true" : "false")} AS \"is_register\", '{use.Name}' AS \"name\", '{use.PropertyName}' AS \"field\", "
            + $"count(*) AS \"count\"\n    FROM {use.Table} \"stored\" WHERE \"stored\".{Naming.Quote(use.ColumnName)} = {parameter}"));
        sql.Append("SELECT \"use\".\"is_register\", \"use\".\"name\", \"use\".\"field\", \"use\".\"count\"\nFROM (\n    ")
            .Append(branches)
            .Append($"\n) AS \"use\"\nWHERE {parameter} <> {EmptyReference} AND \"use\".\"count\" > 0\n")
            .Append("ORDER BY \"use\".\"name\", \"use\".\"is_register\", \"use\".\"field\"");
        return sql.Build();
    }

    // The flags of the parent of an element: whether it is stored, is a group where only a group can stand above, has the owner of the element in an owned catalog, and does not have the element among its ancestors or as itself.
    private static void AddParentFlags(List<string> columns, CatalogDefinition catalog, string id, string parent, string? owner)
    {
        var table = catalog.QuotedTableName;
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

    /// <summary>
    /// What made a move answer no row: whether the element is stored and still of the version
    /// given, other than zero, and whether the parent can stand above it, as <see cref="Refusals(CatalogDefinition, CatalogElement)"/>
    /// tells it for one element. In an owned catalog the parent is looked for with the owner the
    /// element is stored with, which a move does not change.
    /// </summary>
    internal SqlStatement MoveRefusals(CatalogDefinition catalog, Guid id, Guid? parent, long version = 0)
    {
        var sql = new SqlText();
        var table = catalog.QuotedTableName;
        var idParameter = sql.Param(id);
        var columns = new List<string> { $"EXISTS (SELECT 1 FROM {table} WHERE \"id\" = {idParameter}) AS \"stored\"" };
        if (version != 0)
        {
            columns.Add($"EXISTS (SELECT 1 FROM {table} WHERE \"id\" = {idParameter} AND {RowVersion} = {sql.Param(version)}) AS \"unchanged\"");
        }

        if (parent is { } above)
        {
            AddParentFlags(columns, catalog, idParameter, sql.Param(above), catalog.IsOwned ? $"(SELECT \"owner\" FROM {table} WHERE \"id\" = {idParameter})" : null);
        }

        sql.Append("SELECT ").Append(string.Join(", ", columns));
        return sql.Build();
    }

    /// <summary>
    /// What made a delete or a mark by id answer no row: whether the element is stored, whether
    /// it is still of the version given, whether it has children, and whether a predefined
    /// element is in its way. "predefined" is the name of the predefined element the row is, and
    /// NULL when it is none; "owns_predefined" says that the catalogs the element owns hold one
    /// under it, which a delete would take along; "reaches_predefined" says that a mark would
    /// reach one, under the element or in the catalogs it owns.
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

        if (catalog.HasPredefined)
        {
            // The name as the row stores it: NULL for an element that is not predefined, as for one that is not stored.
            columns.Add($"(SELECT \"predefined\" FROM {table} WHERE \"id\" = {parameter}) AS \"predefined\"");
        }

        var owned = OwnedUnder(catalog).Where(owned => owned.HasPredefined).ToList();
        if (owned.Count > 0)
        {
            columns.Add($"({string.Join(" OR ", PredefinedOwned(catalog, parameter))}) AS \"owns_predefined\"");
        }

        // A mark reaches what is under the element and what it owns, under it included: none of them may be predefined. In a flat catalog what it owns is what a delete takes, and "owns_predefined" says it.
        var reached = new List<string>();
        if (catalog.IsHierarchical && catalog.HasPredefined)
        {
            reached.Add($"EXISTS ({PredefinedUnder(catalog, parameter)})");
        }

        if (catalog.IsHierarchical)
        {
            reached.AddRange(owned.Select(ownedCatalog =>
                PredefinedIn(ownedCatalog, OwnedBy(ownedCatalog, catalog, IdsOf(catalog, parameter, wholeTree: true)))));
        }

        if (reached.Count > 0)
        {
            columns.Add($"({string.Join(" OR ", reached)}) AS \"reaches_predefined\"");
        }

        sql.Append("SELECT ").Append(string.Join(", ", columns));
        return sql.Build();
    }

    /// <summary>
    /// Inserts a set of elements in one statement, as a whole: nothing is written when one
    /// element is refused, and no error of the database aborts the transaction. Every element
    /// is checked as <see cref="Insert(CatalogDefinition, CatalogElement)"/> checks one, and its id and its code are free among
    /// the stored rows: a violation of uniqueness would abort the transaction without naming
    /// the element. The parent of an element of the set is stored before the set is written,
    /// so there are no ancestors to walk. An element is never inserted marked, and the name of
    /// a predefined element is written as the element carries it, which a write of the
    /// predefined elements alone gives it. The statement answers the id and the version of
    /// every new row.
    /// </summary>
    internal SqlStatement InsertMany<T>(CatalogDefinition catalog, IReadOnlyList<T> elements)
        where T : CatalogElement
    {
        var sql = new SqlText();
        var table = catalog.QuotedTableName;
        var columns = catalog.Columns.Where(column => column != "deletion_mark").ToList();
        var checks = new List<string> { $"NOT {IdTaken(catalog)}" };
        if (CodeTaken(catalog, updating: false) is { } code)
        {
            checks.Add($"NOT {code}");
        }

        if (catalog.IsHierarchical)
        {
            checks.Add(ParentStands(catalog));
        }

        if (catalog.IsOwned)
        {
            checks.Add(OwnerExists(catalog));
        }

        checks.AddRange(RequisiteChecks(catalog, OfSet));

        // Every column of the table is written, the mark as false: an element is never inserted marked.
        var values = catalog.Columns.Select(column => column == "deletion_mark" ? "false" : Naming.Quote(column));
        sql.Append("WITH ").Append(SetCte(sql, ColumnsOf(catalog, elements, columns))).Append(",\n")
            .Append(Checked(columns, checks)).Append('\n')
            .Append($"INSERT INTO {table} ({QuoteColumns(WithTenant(catalog.Columns))})\nSELECT {TenantValue}{string.Join(", ", values)}\nFROM \"checked\"\nWHERE {AllOrNothing}\nRETURNING \"id\", {RowVersion}");
        return sql.Build();
    }

    /// <summary>
    /// Updates a set of stored elements in one statement, as a whole: nothing is written when
    /// one element is refused, and no error of the database aborts the transaction. Every
    /// element is checked as <see cref="Update(CatalogDefinition, CatalogElement)"/> checks one, with what a set alone needs: the
    /// parent is looked for among the ancestors of the element in the tree as the set would
    /// leave it, as two moves that pass alone can make a cycle together. A parent of the set
    /// is stored before the set is written. The statement answers the id and the version of
    /// every written row.
    /// </summary>
    /// <exception cref="NotSupportedException">The catalog stores nothing an update could change.</exception>
    internal SqlStatement UpdateMany<T>(CatalogDefinition catalog, IReadOnlyList<T> elements)
        where T : CatalogElement
    {
        var changed = catalog.Columns.Where(column => column != "id" && column != "is_group" && column != "deletion_mark" && column != "predefined").ToList();
        if (changed.Count == 0)
        {
            throw new NotSupportedException(
                $"The catalog '{catalog.Name}' stores no code, no description, no parent, no owner and no requisite: "
                + "an element of it has nothing to update.");
        }

        var sql = new SqlText();
        var table = catalog.QuotedTableName;
        List<string> columns = ["id", .. changed];
        if (catalog.HasGroups)
        {
            columns.Add("is_group");
        }

        columns.Add("version");
        sql.Append("WITH ");
        if (catalog.IsHierarchical)
        {
            sql.Append("RECURSIVE ");
        }

        sql.Append(SetCte(sql, ColumnsOf(catalog, elements, columns)));
        if (catalog.IsHierarchical)
        {
            sql.Append(",\n").Append(AboveOfSet(catalog).TrimEnd());
        }

        var checks = new List<string>
        {
            $"EXISTS (SELECT 1 FROM {table} \"stored\" WHERE \"stored\".\"id\" = \"set\".\"id\" AND {StoredVersion} = \"set\".\"version\")",
        };
        if (catalog.HasGroups)
        {
            // The kind of a stored element cannot change: a group stays a group, an element an element.
            checks.Add($"EXISTS (SELECT 1 FROM {table} \"stored\" WHERE \"stored\".\"id\" = \"set\".\"id\" AND \"stored\".\"is_group\" = \"set\".\"is_group\")");
        }

        if (catalog.IsHierarchical)
        {
            checks.Add(ParentStands(catalog));
            checks.Add($"NOT {CycleInSet}");
        }

        if (catalog.IsOwned)
        {
            checks.Add(OwnerExists(catalog));
            if (catalog.IsHierarchical)
            {
                // What is under the element keeps its owner: under a parent of another owner it could not be written.
                checks.Add($"NOT {ChildrenOfAnotherOwner(catalog)}");
            }
        }

        checks.AddRange(RequisiteChecks(catalog, OfSet));

        if (CodeTaken(catalog, updating: true) is { } code)
        {
            checks.Add($"NOT {code}");
        }

        sql.Append(",\n").Append(Checked(columns, checks)).Append('\n')
            .Append($"UPDATE {table} AS \"stored\"\nSET {string.Join(", ", changed.Select(column => $"{Naming.Quote(column)} = \"checked\".{Naming.Quote(column)}"))}\n")
            .Append($"FROM \"checked\"\nWHERE \"stored\".\"id\" = \"checked\".\"id\"\n  AND {AllOrNothing}\nRETURNING \"stored\".\"id\", (\"stored\".\"xmin\"::text)::bigint");
        return sql.Build();
    }

    /// <summary>
    /// Deletes a set of elements with nothing under them in one statement, as a whole: nothing
    /// is deleted when one is refused, and no error of the database aborts the transaction.
    /// Every element is checked as <see cref="Delete(CatalogDefinition, Guid, long)"/> checks one, a predefined
    /// element and the owner of one among them. The statement answers the id of every deleted
    /// row.
    /// </summary>
    internal SqlStatement DeleteMany(CatalogDefinition catalog, IReadOnlyList<(Guid Id, long Version)> rows)
    {
        var sql = new SqlText();
        var table = catalog.QuotedTableName;
        var checks = new List<string>
        {
            $"EXISTS (SELECT 1 FROM {table} WHERE \"id\" = \"set\".\"id\")",
            $"(\"set\".\"version\" = 0 OR EXISTS (SELECT 1 FROM {table} WHERE \"id\" = \"set\".\"id\" AND {RowVersion} = \"set\".\"version\"))",
        };
        if (catalog.IsHierarchical)
        {
            checks.Add($"NOT EXISTS (SELECT 1 FROM {table} \"child\" WHERE \"child\".\"parent\" = \"set\".\"id\")");
        }

        if (catalog.HasPredefined)
        {
            checks.Add($"NOT EXISTS (SELECT 1 FROM {table} WHERE \"id\" = \"set\".\"id\" AND \"predefined\" IS NOT NULL)");
        }

        checks.AddRange(PredefinedOwned(catalog, "\"set\".\"id\"").Select(exists => $"NOT {Indented(exists, 8)}"));

        sql.Append("WITH ").Append(SetCte(sql, ColumnsOf(rows))).Append(",\n")
            .Append(Checked(["id", "version"], checks)).Append(",\n")
            .Append($"\"deleted\" AS (\n    DELETE FROM {table}\n    WHERE \"id\" IN (SELECT \"id\" FROM \"checked\")\n      AND {AllOrNothing}\n    RETURNING \"id\"\n)\n")
            .Append("SELECT \"id\" FROM \"deleted\"");
        return sql.Build();
    }

    /// <summary>
    /// Deletes the elements of every catalog the catalog owns, of those they own, and so on,
    /// for every element of a set: an owner takes them with it. One statement per catalog. The
    /// elements have nothing under them when these run, as the delete answered every row, so
    /// their ids alone are the source.
    /// </summary>
    internal IReadOnlyList<SqlStatement> DeleteOwned(CatalogDefinition catalog, IReadOnlyList<Guid> ids) =>
        OwnedUnder(catalog).Select(owned =>
        {
            var sql = new SqlText();
            var source = (Sql: $"SELECT \"id\" FROM unnest({sql.ParamArray(typeof(Guid), ids.Select(id => (object?)id).ToArray())}) AS \"source\" (\"id\")", One: false);
            sql.Append($"DELETE FROM {owned.QuotedTableName} WHERE {OwnedBy(owned, catalog, source)}");
            return sql.Build();
        }).ToList();

    /// <summary>
    /// What made a write of a set answer fewer rows than the set has: one row per element,
    /// with the flags of the checks of its write, by name. On an insert "id_taken",
    /// "code_taken" and the flags of the parent and of the owner; on an update what
    /// <see cref="Refusals(CatalogDefinition, CatalogElement)"/> answers for one element, with
    /// "code_taken", and "cycle" looked for in the tree as the set would leave it.
    /// </summary>
    internal SqlStatement Refusals<T>(CatalogDefinition catalog, IReadOnlyList<T> elements, bool inserting)
        where T : CatalogElement
    {
        var sql = new SqlText();
        var table = catalog.QuotedTableName;
        var columns = new List<string> { "id" };
        if (!inserting)
        {
            columns.Add("version");
        }

        if (catalog.IsHierarchical)
        {
            columns.Add("parent");
        }

        if (catalog.IsOwned)
        {
            columns.Add("owner");
        }

        if (CodeTaken(catalog, updating: !inserting) is not null)
        {
            columns.Add("code");
        }

        if (_checkReferences)
        {
            // The flags of the references read the value of each requisite in the rows of the set.
            columns.AddRange(ReferencesOf(catalog).Select(field => field.ColumnName));
        }

        sql.Append("WITH ");
        if (!inserting && catalog.IsHierarchical)
        {
            sql.Append("RECURSIVE ");
        }

        sql.Append(SetCte(sql, ColumnsOf(catalog, elements, columns)));
        if (!inserting && catalog.IsHierarchical)
        {
            sql.Append(",\n").Append(AboveOfSet(catalog));
        }
        else
        {
            sql.Append('\n');
        }

        var flags = new List<string>();
        if (!inserting)
        {
            flags.Add($"EXISTS (SELECT 1 FROM {table} WHERE \"id\" = \"set\".\"id\") AS \"stored\"");
            flags.Add($"EXISTS (SELECT 1 FROM {table} WHERE \"id\" = \"set\".\"id\" AND {RowVersion} = \"set\".\"version\") AS \"unchanged\"");
            if (catalog.HasGroups)
            {
                flags.Add($"COALESCE((SELECT \"is_group\" FROM {table} WHERE \"id\" = \"set\".\"id\"), false) AS \"stored_is_group\"");
            }
        }

        if (catalog.IsHierarchical)
        {
            // A row at the root has no parent to check: the flag is true for it.
            flags.Add($"(\"set\".\"parent\" IS NULL OR EXISTS (SELECT 1 FROM {table} WHERE \"id\" = \"set\".\"parent\")) AS \"parent_exists\"");
            if (catalog.HasGroups)
            {
                flags.Add($"(\"set\".\"parent\" IS NULL OR COALESCE((SELECT \"is_group\" FROM {table} WHERE \"id\" = \"set\".\"parent\"), false)) AS \"parent_is_group\"");
            }

            if (catalog.IsOwned)
            {
                flags.Add($"(\"set\".\"parent\" IS NULL OR EXISTS (SELECT 1 FROM {table} WHERE \"id\" = \"set\".\"parent\" AND \"owner\" = \"set\".\"owner\")) AS \"parent_owner\"");
            }
        }

        if (catalog.IsOwned)
        {
            flags.Add($"{OwnerExists(catalog)} AS \"owner_exists\"");
            if (catalog.IsHierarchical)
            {
                flags.Add($"{ChildrenOfAnotherOwner(catalog)} AS \"children_of_another_owner\"");
            }
        }

        if (!inserting && catalog.IsHierarchical)
        {
            flags.Add($"{CycleInSet} AS \"cycle\"");
        }

        AddReferenceFlags(flags, catalog, OfSet);

        if (inserting)
        {
            flags.Add($"{IdTaken(catalog)} AS \"id_taken\"");
        }

        if (CodeTaken(catalog, updating: !inserting) is { } code)
        {
            flags.Add($"{code} AS \"code_taken\"");
        }

        sql.Append("SELECT \"id\",\n    ").Append(string.Join(",\n    ", flags)).Append("\nFROM \"set\"");
        return sql.Build();
    }

    /// <summary>
    /// What made a delete of a set answer fewer rows than the set has: one row per element,
    /// with "stored", "unchanged", "has_children", and what a predefined element refused:
    /// "predefined", the name of the predefined element the row is, and "owns_predefined".
    /// </summary>
    internal SqlStatement RowRefusals(CatalogDefinition catalog, IReadOnlyList<(Guid Id, long Version)> rows)
    {
        var sql = new SqlText();
        var table = catalog.QuotedTableName;
        var flags = new List<string>
        {
            $"EXISTS (SELECT 1 FROM {table} WHERE \"id\" = \"set\".\"id\") AS \"stored\"",
            $"(\"set\".\"version\" = 0 OR EXISTS (SELECT 1 FROM {table} WHERE \"id\" = \"set\".\"id\" AND {RowVersion} = \"set\".\"version\")) AS \"unchanged\"",
        };
        if (catalog.IsHierarchical)
        {
            flags.Add($"EXISTS (SELECT 1 FROM {table} \"child\" WHERE \"child\".\"parent\" = \"set\".\"id\") AS \"has_children\"");
        }

        if (catalog.HasPredefined)
        {
            flags.Add($"(SELECT \"predefined\" FROM {table} WHERE \"id\" = \"set\".\"id\") AS \"predefined\"");
        }

        var owned = PredefinedOwned(catalog, "\"set\".\"id\"").Select(exists => Indented(exists, 4)).ToList();
        if (owned.Count > 0)
        {
            flags.Add($"({string.Join(" OR ", owned)}) AS \"owns_predefined\"");
        }

        sql.Append("WITH ").Append(SetCte(sql, ColumnsOf(rows))).Append('\n')
            .Append("SELECT \"id\",\n    ").Append(string.Join(",\n    ", flags)).Append("\nFROM \"set\"");
        return sql.Build();
    }

    /// <summary>
    /// Locks the predefined elements of a catalog until the end of the transaction: two sessions
    /// that write the ones that are absent wait for one another, and the second reads what the
    /// first stored before it writes, so it writes nothing twice.
    /// </summary>
    internal SqlStatement LockPredefined(CatalogDefinition catalog)
    {
        var sql = new SqlText();

        // The tenant is the setting of the transaction: the predefined elements of one tenant are not those of another.
        var key = _tenancy is null
            ? $"'cat.{catalog.Name}|predefined'"
            : $"'cat.{catalog.Name}|predefined|' || coalesce({_tenancy.Value}::text, '')";
        sql.Append($"SELECT pg_advisory_xact_lock(hashtextextended({key}, 0))");
        return sql.Build();
    }

    /// <summary>
    /// The predefined elements stored in a catalog, by name and id: what tells a write of them
    /// which declarations are absent, and where a parent or an owner given by a name is stored.
    /// </summary>
    internal SqlStatement StoredPredefined(CatalogDefinition catalog)
    {
        var sql = new SqlText();
        sql.Append($"SELECT \"predefined\", \"id\"\nFROM {catalog.QuotedTableName}\nWHERE \"predefined\" IS NOT NULL\nORDER BY \"predefined\"");
        return sql.Build();
    }

    /// <summary>
    /// Locks the code series of the elements a write is to number until the end of the
    /// transaction: the whole catalog, the owner, or the parent, where the root is one series.
    /// The write reads the greatest code stored after the lock, so that two writes never take
    /// one number. The scopes are locked in the order given: every session sorts them the same
    /// way, so that two sets never wait for each other.
    /// </summary>
    /// <param name="catalog">The catalog with autonumbering whose code series are locked.</param>
    /// <param name="scopes">
    /// The owners, or the parents, of the elements to number, each once and in ascending order,
    /// the root first. Nothing is read from it where the whole catalog is one series.
    /// </param>
    internal SqlStatement LockSeries(CatalogDefinition catalog, IReadOnlyList<Guid?> scopes)
    {
        var sql = new SqlText();

        // The tenant is the setting of the transaction: the series of one tenant do not wait for those of another.
        var tenant = _tenancy is null ? string.Empty : $"coalesce({_tenancy.Value}::text, '')";
        if (catalog.CodeSeries == CodeSeries.WholeCatalog)
        {
            var whole = _tenancy is null ? $"'cat.{catalog.Name}'" : $"'cat.{catalog.Name}|' || {tenant}";
            sql.Append($"SELECT pg_advisory_xact_lock(hashtextextended({whole}, 0))");
            return sql.Build();
        }

        var byOwner = catalog.CodeSeries == CodeSeries.WithinOwner;
        var key = byOwner ? "\"source\".\"owner\"::text" : "coalesce(\"source\".\"parent\"::text, '')";
        var series = _tenancy is null ? string.Empty : $"{tenant} || '|' || ";
        sql.Append($"SELECT pg_advisory_xact_lock(hashtextextended('cat.{catalog.Name}|' || {series}{key}, 0))\n")
            .Append($"FROM unnest({sql.ParamArray(byOwner ? typeof(Guid) : typeof(Guid?), scopes.Select(scope => (object?)scope).ToArray())}) AS \"source\" (\"{(byOwner ? "owner" : "parent")}\")");
        return sql.Build();
    }

    /// <summary>
    /// The greatest code stored under each prefix in each code series of the elements a write is
    /// to number: one row per series and prefix, with null when the series has no code in the
    /// room the prefix leaves. The code is read backwards from the top of that room, by the
    /// index of the code series. It can be of another form than the ones the library gives: the
    /// write checks it, and asks <see cref="GreatestExactCodes"/> for the series where it is.
    /// </summary>
    internal SqlStatement GreatestCodes(CatalogDefinition catalog, IReadOnlyList<(Guid? Scope, string Prefix)> targets) =>
        Greatest(catalog, targets, exact: false);

    /// <summary>
    /// The greatest code stored under each prefix in each code series among the codes of the
    /// form the library gives: the prefix and a number in all the remaining digits. One row per
    /// series and prefix, with null when there is none. The form is checked row by row, which
    /// makes the planner expect few rows and read the whole series: <see cref="GreatestCodes"/>
    /// answers first, and this one only for what it found of another form.
    /// </summary>
    internal SqlStatement GreatestExactCodes(CatalogDefinition catalog, IReadOnlyList<(Guid? Scope, string Prefix)> targets) =>
        Greatest(catalog, targets, exact: true);

    private SqlStatement Greatest(CatalogDefinition catalog, IReadOnlyList<(Guid? Scope, string Prefix)> targets, bool exact)
    {
        var sql = new SqlText();
        var byOwner = catalog.CodeSeries == CodeSeries.WithinOwner;
        var source = Naming.Quote("source");
        var series = Naming.Quote("series");
        var prefix = $"{series}.{Naming.Quote("prefix")}";
        var length = catalog.CodeLength;
        var form = new List<string>();
        if (exact)
        {
            form.Add($"char_length(\"stored\".\"code\") = {length}");
            form.Add($"left(\"stored\".\"code\", char_length({prefix})) = {prefix}");
            form.Add($"substring(\"stored\".\"code\" from char_length({prefix}) + 1) ~ '^[0-9]+$'");
        }

        var scopes = catalog.CodeSeries == CodeSeries.WholeCatalog
            ? null
            : sql.ParamArray(byOwner ? typeof(Guid) : typeof(Guid?), targets.Select(target => (object?)target.Scope).ToArray());
        var prefixes = sql.ParamArray(typeof(string), targets.Select(target => (object?)target.Prefix).ToArray());

        // The room a prefix leaves runs from the prefix and zeroes to the prefix and nines: no code of any other form stands below its lower bound.
        string Lookup(string? where, string order)
        {
            var conditions = new List<string>();
            if (where is not null)
            {
                conditions.Add(where);
            }

            conditions.Add($"\"stored\".\"code\" >= {prefix} || repeat('0', {length} - char_length({prefix}))");
            conditions.Add($"\"stored\".\"code\" <= {prefix} || repeat('9', {length} - char_length({prefix}))");
            conditions.AddRange(form);
            return "LEFT JOIN LATERAL (\n"
                + $"    SELECT \"stored\".\"code\"\n    FROM {catalog.QuotedTableName} \"stored\"\n"
                + $"    WHERE {string.Join("\n      AND ", conditions)}\n"
                + $"    ORDER BY {order}\n    LIMIT 1\n) AS \"greatest\" ON true";
        }

        if (catalog.CodeSeries == CodeSeries.WholeCatalog)
        {
            sql.Append($"SELECT {prefix}, \"greatest\".\"code\"\n")
                .Append($"FROM (SELECT DISTINCT \"prefix\" FROM unnest({prefixes}) AS {source} (\"prefix\")) AS {series}\n")
                .Append(Lookup(null, "\"stored\".\"code\" DESC"));
            return sql.Build();
        }

        var pairs = $"unnest({scopes}, {prefixes}) AS {source} (\"{(byOwner ? "owner" : "parent")}\", \"prefix\")";
        if (byOwner)
        {
            sql.Append($"SELECT {series}.\"owner\", {prefix}, \"greatest\".\"code\"\n")
                .Append($"FROM (SELECT DISTINCT \"owner\", \"prefix\" FROM {pairs}) AS {series}\n")
                .Append(Lookup("\"stored\".\"owner\" = \"series\".\"owner\"", "\"stored\".\"code\" DESC"));
            return sql.Build();
        }

        // The root has no parent to be equal to, and the planner orders by the code alone only under an equality: its rows are read by the whole key of the index, backwards, where they come first.
        sql.Append($"SELECT {series}.\"parent\", {prefix}, \"greatest\".\"code\"\n")
            .Append($"FROM (SELECT DISTINCT \"parent\", \"prefix\" FROM {pairs} WHERE \"parent\" IS NOT NULL) AS {series}\n")
            .Append(Lookup("\"stored\".\"parent\" = \"series\".\"parent\"", "\"stored\".\"code\" DESC"))
            .Append("\nUNION ALL\n")
            .Append($"SELECT NULL, {prefix}, \"greatest\".\"code\"\n")
            .Append($"FROM (SELECT DISTINCT \"prefix\" FROM {pairs} WHERE \"parent\" IS NULL) AS {series}\n")
            .Append(Lookup("\"stored\".\"parent\" IS NULL", "\"stored\".\"parent\" DESC, \"stored\".\"code\" DESC"));
        return sql.Build();
    }

    // The rows of a set with "ok", whether every check of the row passes: the write of the set stands on all of them passing.
    private static string Checked(IEnumerable<string> columns, IEnumerable<string> checks)
    {
        var list = checks.ToList();
        return $"\"checked\" AS (\n    SELECT {QuoteColumns(columns)}, "
            + (list.Count == 1
                ? $"({list[0]}) AS \"ok\"\n"
                : $"(\n        {string.Join("\n        AND ", list)}\n    ) AS \"ok\"\n")
            + "    FROM \"set\"\n)";
    }

    /// <summary>The CTE "set" of a statement over a set: the rows as <see cref="SetSource"/> gives them.</summary>
    private static string SetCte(SqlText sql, IReadOnlyList<SetColumn> columns) =>
        $"\"set\" AS (\n    {SetSource(sql, columns)}\n)";

    // The rows of a set from one array parameter per column, in the order of the set.
    private static string SetSource(SqlText sql, IReadOnlyList<SetColumn> columns) =>
        $"SELECT * FROM unnest({string.Join(", ", columns.Select(column => sql.ParamArray(column.ElementType, column.Values)))}) AS \"source\" ({QuoteColumns(columns.Select(column => column.Name))})";

    private static List<SetColumn> ColumnsOf<T>(CatalogDefinition catalog, IReadOnlyList<T> elements, IEnumerable<string> columns)
        where T : CatalogElement =>
        columns.Select(column => new SetColumn(column, ArrayType(catalog, column), elements.Select(element => Stored(catalog, element, column)).ToArray())).ToList();

    private static List<SetColumn> ColumnsOf(IReadOnlyList<(Guid Id, long Version)> rows) =>
    [
        new("id", typeof(Guid), rows.Select(row => (object?)row.Id).ToArray()),
        new("version", typeof(long), rows.Select(row => (object?)row.Version).ToArray()),
    ];

    // The type of the elements of the array of a column: what the property declares, an enumeration as its underlying integer, a reference as the id it holds.
    private static Type ArrayType(CatalogDefinition catalog, string column) => column switch
    {
        "id" => typeof(Guid),
        "code" or "description" => typeof(string),
        "parent" or "owner" => typeof(Guid?),
        "is_group" => typeof(bool),
        "predefined" => typeof(string),
        "version" => typeof(long),
        _ => StoredType(catalog.Requisites.First(field => field.ColumnName == column).ClrType),
    };

    // A requisite is sent as PostgreSQL stores it: an enumeration as its underlying integer, a reference as the id it holds, and a nullable one in a nullable array.
    private static Type StoredType(Type clrType)
    {
        var declared = Nullable.GetUnderlyingType(clrType) ?? clrType;
        var stored = declared.IsEnum
            ? Enum.GetUnderlyingType(declared)
            : ReferenceType.ElementOf(declared) is not null ? typeof(Guid) : declared;
        return clrType != declared && stored.IsValueType ? typeof(Nullable<>).MakeGenericType(stored) : stored;
    }

    // Whether an element of a set has the id of a stored row: the primary key would refuse it.
    private static string IdTaken(CatalogDefinition catalog) =>
        $"EXISTS (SELECT 1 FROM {catalog.QuotedTableName} \"stored\" WHERE \"stored\".\"id\" = \"set\".\"id\")";

    /// <summary>
    /// Whether an element of a set has the code of a stored row, as the index of the code
    /// series would refuse it: a NULL is no value to tell rows apart, and a group may have no
    /// code. Null when the catalog checks no codes.
    /// </summary>
    private string? CodeTaken(CatalogDefinition catalog, bool updating)
    {
        if (!catalog.HasCode || catalog.CodeSeries == CodeSeries.None)
        {
            return null;
        }

        var equal = string.Join(" AND ", CodeKey(catalog).Select(column => $"\"stored\".{Naming.Quote(column)} IS NOT DISTINCT FROM \"set\".{Naming.Quote(column)}"));
        var another = updating ? " AND \"stored\".\"id\" <> \"set\".\"id\"" : string.Empty;
        var coded = catalog.HasGroups ? " AND \"set\".\"code\" IS NOT NULL" : string.Empty;
        return $"EXISTS (SELECT 1 FROM {catalog.QuotedTableName} \"stored\" WHERE {equal}{another}{coded})";
    }

    // The parent of an element of a set is a stored row, as a set refers to nothing of its own: it exists, and is a group where only a group can stand above.
    private static string ParentStands(CatalogDefinition catalog)
    {
        var table = catalog.QuotedTableName;
        var owner = catalog.IsOwned ? " AND \"owner\" = \"set\".\"owner\"" : string.Empty;
        return catalog.HasGroups
            ? $"(\"set\".\"parent\" IS NULL OR EXISTS (SELECT 1 FROM {table} WHERE \"id\" = \"set\".\"parent\" AND \"is_group\"{owner}))"
            : $"(\"set\".\"parent\" IS NULL OR EXISTS (SELECT 1 FROM {table} WHERE \"id\" = \"set\".\"parent\"{owner}))";
    }

    private static string OwnerExists(CatalogDefinition catalog) =>
        $"EXISTS (SELECT 1 FROM {catalog.Owner!.QuotedTableName} WHERE \"id\" = \"set\".\"owner\")";

    private static string ChildrenOfAnotherOwner(CatalogDefinition catalog) =>
        $"EXISTS (SELECT 1 FROM {catalog.QuotedTableName} WHERE \"parent\" = \"set\".\"id\" AND \"owner\" IS DISTINCT FROM \"set\".\"owner\")";

    // Whether the element of the set is among the ancestors of its new parent, in the rows of "above".
    private const string CycleInSet = "EXISTS (SELECT 1 FROM \"above\" WHERE \"id\" = \"set\".\"id\" AND \"ancestor\" = \"set\".\"id\")";

    /// <summary>
    /// The ancestors of the new parent of every element of a set, in the tree as the set would
    /// leave it: an element the set writes stands under the parent the set gives it, a null at
    /// the root included, and every other under the parent it is stored with. A row of the walk
    /// is told by "id", the element of the set, and by "ancestor".
    /// </summary>
    private static string AboveOfSet(CatalogDefinition catalog)
    {
        var table = catalog.QuotedTableName;
        return "\"above\" AS (\n"
            + $"    SELECT \"set\".\"id\", \"element\".\"id\" AS \"ancestor\", {ParentAsLeft} AS \"parent\"\n"
            + $"    FROM \"set\"\n        JOIN {table} \"element\" ON \"element\".\"id\" = \"set\".\"parent\"\n"
            + "        LEFT JOIN \"set\" \"written\" ON \"written\".\"id\" = \"element\".\"id\"\n"
            + $"    UNION ALL\n    SELECT \"above\".\"id\", \"element\".\"id\", {ParentAsLeft}\n"
            + $"    FROM \"above\"\n        JOIN {table} \"element\" ON \"element\".\"id\" = \"above\".\"parent\"\n"
            + "        LEFT JOIN \"set\" \"written\" ON \"written\".\"id\" = \"element\".\"id\"\n"
            + $"){VisitedByElement}";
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

    private CatalogDefinition Hierarchical(Type elementType, string operation) => Hierarchical(_model.GetCatalog(elementType), operation);

    private CatalogDefinition Hierarchical(CatalogDefinition catalog, string operation)
    {
        if (!catalog.IsHierarchical)
        {
            throw new InvalidOperationException(
                $"'{catalog.ElementType.FullName}' is not hierarchical, so it has no parents: {operation} needs a hierarchical catalog.");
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
