using System.Linq.Expressions;
using Infobase.Documents;
using Infobase.Registers;

namespace Infobase;

public sealed partial class InfobaseSqlBuilder
{
    /// <summary>The schema of the document kinds and the table and the indexes of every document kind.</summary>
    private string DocumentScript()
    {
        if (_model.Documents.Count == 0)
        {
            return string.Empty;
        }

        var sql = new SqlText();
        sql.AppendLine("CREATE SCHEMA IF NOT EXISTS \"doc\";");
        foreach (var kind in _model.Documents)
        {
            sql.AppendLine(CreateDocumentTable(kind));
            if (kind.HasNumbers)
            {
                sql.AppendLine(CreateNumberIndex(kind));
            }

            sql.AppendLine(CreateDateIndex(kind));
            if (_tenancy is not null)
            {
                sql.AppendLine(RowSecurity("doc", kind.Name));
            }
        }

        return sql.Build().Text;
    }

    private string CreateDocumentTable(DocumentDefinition kind)
    {
        var columns = new List<string>();
        if (_tenancy is not null)
        {
            columns.Add($"    {_tenancy.QuotedColumnName} uuid NOT NULL");
        }

        columns.Add("    \"id\" uuid NOT NULL");
        if (kind.HasNumbers)
        {
            columns.Add($"    \"number\" varchar({kind.NumberLength}) NOT NULL");
        }

        // The start of the period of the number, as an instant: the numbers are unique within it. PostgreSQL cuts it from the date in the zone of the store, so that a write reads no rule of the zone; as a date it would be read through the time zone of the session.
        if (kind.HasPeriodicNumbers)
        {
            columns.Add("    \"number_period\" timestamptz NOT NULL");
        }

        columns.Add("    \"date\" timestamptz NOT NULL");
        columns.Add("    \"posted\" boolean NOT NULL");
        columns.Add("    \"deletion_mark\" boolean NOT NULL");
        columns.AddRange(kind.Requisites.Select(field => $"    {field.QuotedColumnName} {field.SqlType}"));
        columns.Add($"    CONSTRAINT {Naming.Quote("pk_" + kind.Name)} PRIMARY KEY ({QuoteColumns(WithTenant(["id"]))})");
        return $"CREATE TABLE IF NOT EXISTS {kind.QuotedTableName} (\n{string.Join(",\n", columns)}\n);";
    }

    // The numbers are unique within the period of the number, and across the whole kind where there is none. The tenant of the store comes first: a number is unique within a tenant.
    private string CreateNumberIndex(DocumentDefinition kind) =>
        $"CREATE UNIQUE INDEX IF NOT EXISTS {Naming.Quote("ux_" + kind.Name + "_number")} ON {kind.QuotedTableName} "
        + $"({QuoteColumns(WithTenant(kind.HasPeriodicNumbers ? ["number_period", "number"] : ["number"]))});";

    // Documents are read in the order of their date, the id ending a tie: the index carries that whole order.
    private string CreateDateIndex(DocumentDefinition kind) =>
        $"CREATE INDEX IF NOT EXISTS {Naming.Quote("ix_" + kind.Name + "_date")} ON {kind.QuotedTableName} ({QuoteColumns(WithTenant(["date", "id"]))});";

    /// <summary>The document of a document kind with the id, with every column the document kind stores.</summary>
    private SqlStatement Get(DocumentDefinition kind, Guid id)
    {
        var sql = new SqlText();
        sql.Append($"SELECT {SelectedColumns(kind)}\nFROM {kind.QuotedTableName}\nWHERE \"id\" = {sql.Param(id)}");
        return sql.Build();
    }

    /// <summary>
    /// The first document of a document kind with the number, in the order of the document kind.
    /// Where the numbers are unique within a period, the document is looked for in the period of
    /// the date given.
    /// </summary>
    /// <param name="number">The number of the document.</param>
    /// <param name="date">A date whose period of the number the document is looked for in; any date of the period does.</param>
    /// <exception cref="InvalidOperationException">
    /// The document kind has no number, or its numbers are unique within a period and no date is given.
    /// </exception>
    public SqlStatement FindByNumber<T>(string number, DateTimeOffset? date = null)
        where T : Document
    {
        var kind = _model.GetDocument(typeof(T));
        if (!kind.HasNumbers)
        {
            throw new InvalidOperationException(
                $"The document kind '{kind.Name}' has no numbers: give it NumberLength to find its documents by number.");
        }

        var sql = new SqlText();
        sql.Append($"SELECT {SelectedColumns(kind)}\nFROM {kind.QuotedTableName}\nWHERE \"number\" = {sql.Param(number)}");
        if (kind.HasPeriodicNumbers)
        {
            var at = date ?? throw new InvalidOperationException(
                $"The numbers of the document kind '{kind.Name}' are unique within the {Unit(kind.NumberPeriodicity)} of the date of the document: "
                + "give the date of the document to find.");
            sql.Append($"\n    AND \"number_period\" = {NumberPeriod(sql, kind, sql.Param(at))}");
        }

        sql.Append($"\nORDER BY {((IObjectType)kind).Order}\nLIMIT 1");
        return sql.Build();
    }

    // The start of the period of the number of a document as an instant, cut from its date by PostgreSQL in the zone of the store: the same expression in a write and in every read, so that they agree on the period.
    private string NumberPeriod(SqlText sql, DocumentDefinition kind, string date)
    {
        var zone = sql.Param(_timeZoneId);
        return $"date_trunc('{Unit(kind.NumberPeriodicity)}', {date} AT TIME ZONE {zone}) AT TIME ZONE {zone}";
    }

    private static string Unit(NumberPeriodicity periodicity) => periodicity switch
    {
        NumberPeriodicity.Day => "day",
        NumberPeriodicity.Month => "month",
        NumberPeriodicity.Quarter => "quarter",
        _ => "year",
    };

    /// <summary>
    /// Inserts a document. A document is never inserted marked, and it is inserted posted by a
    /// posting alone, which says so. The requisites which are references are checked by the
    /// statement itself, where the store checks references: nothing is written, and no row is
    /// answered, while one names no stored element or document. The period of the number is cut
    /// by PostgreSQL from the date. The statement answers the version of the new row.
    /// </summary>
    /// <param name="kind">The document kind.</param>
    /// <param name="document">The document, prepared, and numbered where it is written without a number.</param>
    /// <param name="posted">Whether the document is inserted posted: a posting of a new document posts it as it inserts it.</param>
    internal SqlStatement Insert(DocumentDefinition kind, Document document, bool posted)
    {
        var sql = new SqlText();
        var parameters = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var column in kind.Columns.Where(column => column is not ("number_period" or "posted" or "deletion_mark")))
        {
            parameters.Add(column, sql.Param(Stored(kind, document, column)));
        }

        var postedParameter = sql.Param(posted);
        var columns = WithTenant(kind.Columns);
        var values = string.Join(", ", columns.Select(Value));
        var insert = $"INSERT INTO {kind.QuotedTableName} ({QuoteColumns(columns)})";
        var checks = RequisiteChecks(kind, field => parameters[field.ColumnName] + AsUuid).ToList();
        if (checks.Count == 0)
        {
            sql.Append($"{insert}\nVALUES\n    ({values})\nRETURNING {RowVersion}");
            return sql.Build();
        }

        sql.Append($"{insert}\nSELECT {values}\nWHERE {string.Join("\n  AND ", checks)}\nRETURNING {RowVersion}");
        return sql.Build();

        // The tenant comes from the transaction, the period of the number from the date by PostgreSQL, and the mark from the statement; every other column is a parameter.
        string Value(string column)
        {
            if (_tenancy is not null && column == _tenancy.ColumnName)
            {
                return _tenancy.Value;
            }

            return column switch
            {
                "number_period" => NumberPeriod(sql, kind, parameters["date"]),
                "posted" => postedParameter,
                "deletion_mark" => "false",
                _ => parameters[column],
            };
        }
    }

    /// <summary>
    /// Updates a stored document with its number, its date and its requisites. Its deletion mark
    /// stays, and so does <c>posted</c> unless the write says what it becomes, as a posting
    /// does. No row is answered when the document is not the version it was read as, or for the
    /// reasons an insert answers none. The period of the number is cut again from the date, as
    /// the date is what the document is written with. The statement answers the version of the
    /// written row.
    /// </summary>
    /// <param name="kind">The document kind.</param>
    /// <param name="document">The document as it was read, with what was changed on it.</param>
    /// <param name="posted">What <c>posted</c> becomes, or null to leave it as it is.</param>
    internal SqlStatement Update(DocumentDefinition kind, Document document, bool? posted)
    {
        var sql = new SqlText();
        var parameters = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var column in kind.Columns.Where(column => column is not ("id" or "number_period" or "posted" or "deletion_mark")))
        {
            parameters.Add(column, sql.Param(Stored(kind, document, column)));
        }

        string? postedParameter = posted is { } flag ? sql.Param(flag) : null;
        var assignments = new List<string>();
        foreach (var column in kind.Columns.Where(column => column is not ("id" or "deletion_mark")))
        {
            if (column == "posted" && postedParameter is null)
            {
                continue;
            }

            assignments.Add(column switch
            {
                "number_period" => $"\"number_period\" = {NumberPeriod(sql, kind, parameters["date"])}",
                "posted" => $"\"posted\" = {postedParameter}",
                _ => $"{Naming.Quote(column)} = {parameters[column]}",
            });
        }

        // An update writes the document as it was read: the row is written only while it is still of that version.
        var conditions = new List<string> { $"\"stored\".\"id\" = {sql.Param(document.Id)}", $"{StoredVersion} = {sql.Param(document.Version)}" };
        conditions.AddRange(RequisiteChecks(kind, field => parameters[field.ColumnName] + AsUuid));
        sql.Append($"UPDATE {kind.QuotedTableName} AS \"stored\"\nSET {string.Join(", ", assignments)}\nWHERE {string.Join("\n  AND ", conditions)}\nRETURNING {RowVersion}");
        return sql.Build();
    }

    /// <summary>
    /// The value a column takes for a document: a column of its table, or the version the
    /// document was read with, which the rows of an update carry.
    /// </summary>
    private static object? Stored(DocumentDefinition kind, Document document, string column) => column switch
    {
        "id" => document.Id,
        "number" => document.Number,
        "date" => document.Date,
        "posted" => document.Posted,
        "deletion_mark" => document.DeletionMark,
        "version" => document.Version,
        _ => kind.Requisites.First(field => field.ColumnName == column).Property.GetValue(document),
    };

    /// <summary>
    /// The conditions that a requisite which is a reference names a stored element of its
    /// catalog or a stored document of its document kind. They stand in the statement where the
    /// store checks references. NULL and the empty reference name nothing, and pass.
    /// </summary>
    /// <param name="kind">The document kind of the document.</param>
    /// <param name="value">The SQL of the value of a requisite in the statement: a parameter.</param>
    private IEnumerable<string> RequisiteChecks(DocumentDefinition kind, Func<DocumentField, string> value)
    {
        if (!_checkReferences)
        {
            return [];
        }

        return kind.Requisites.Where(field => field.Reference is not null).Select(field => RequisiteIsStored(field, value(field)));
    }

    // Whether a value names a stored element of the catalog or a stored document of the document kind a requisite refers to, or nothing at all: NULL and the empty reference pass.
    private string RequisiteIsStored(DocumentField field, string value)
    {
        var noValue = Nullable.GetUnderlyingType(field.ClrType) is not null ? $"{value} IS NULL OR " : string.Empty;
        return $"({noValue}{value} = {EmptyReference} OR EXISTS (SELECT 1 FROM {_model.ReferenceTarget(field.Reference!).QuotedTableName} WHERE \"id\" = {value}))";
    }

    /// <summary>
    /// What made an insert or an update of a document answer no row: whether the document is
    /// stored and still of the version it was read as, and whether every requisite which is a
    /// reference names a stored element or document.
    /// </summary>
    internal SqlStatement Refusals(DocumentDefinition kind, Document document)
    {
        var sql = new SqlText();
        var table = kind.QuotedTableName;
        var id = sql.Param(document.Id);
        var columns = new List<string>
        {
            $"EXISTS (SELECT 1 FROM {table} WHERE \"id\" = {id}) AS \"stored\"",
            $"EXISTS (SELECT 1 FROM {table} WHERE \"id\" = {id} AND {RowVersion} = {sql.Param(document.Version)}) AS \"unchanged\"",
        };

        if (_checkReferences)
        {
            foreach (var field in kind.Requisites.Where(field => field.Reference is not null))
            {
                columns.Add($"{RequisiteIsStored(field, sql.Param(Stored(kind, document, field.ColumnName)) + AsUuid)} AS \"{field.ColumnName}_exists\"");
            }
        }

        sql.Append("SELECT ").Append(string.Join(", ", columns));
        return sql.Build();
    }

    /// <summary>
    /// What made a delete, a mark or an unposting of a document by id answer no row: whether the
    /// document is stored, and whether it is still of the version given.
    /// </summary>
    internal SqlStatement RowRefusals(DocumentDefinition kind, Guid id, long version = 0)
    {
        var sql = new SqlText();
        var table = kind.QuotedTableName;
        var parameter = sql.Param(id);
        var columns = new List<string> { $"EXISTS (SELECT 1 FROM {table} WHERE \"id\" = {parameter}) AS \"stored\"" };
        if (version != 0)
        {
            columns.Add($"EXISTS (SELECT 1 FROM {table} WHERE \"id\" = {parameter} AND {RowVersion} = {sql.Param(version)}) AS \"unchanged\"");
        }

        sql.Append("SELECT ").Append(string.Join(", ", columns));
        return sql.Build();
    }

    /// <summary>
    /// Deletes a document by id. The movements of the document are taken from its registers by
    /// other statements, after this one: the delete answers a row when the document is gone, so
    /// a refusal of it leaves the registers as they were. A version other than zero makes the
    /// statement answer no row when the stored document is not of it.
    /// </summary>
    internal SqlStatement Delete(DocumentDefinition kind, Guid id, long version = 0)
    {
        var sql = new SqlText();
        sql.Append($"DELETE FROM {kind.QuotedTableName} WHERE \"id\" = {sql.Param(id)}{OfVersion(sql, version)}");
        return sql.Build();
    }

    /// <summary>
    /// Clears the posted flag of a document, or sets it: an unposting clears it, before it takes
    /// the movements of the document from the registers. The statement answers no row when the
    /// document is not stored, or when a version other than zero is given and the stored
    /// document is not of it.
    /// </summary>
    internal SqlStatement SetPosted(DocumentDefinition kind, Guid id, bool posted, long version = 0)
    {
        var sql = new SqlText();
        sql.Append($"UPDATE {kind.QuotedTableName} SET \"posted\" = {sql.Param(posted)}\nWHERE \"id\" = {sql.Param(id)}{OfVersion(sql, version)}");
        return sql.Build();
    }

    /// <summary>
    /// Sets or clears the deletion mark of a document. Setting the mark clears <c>posted</c>
    /// too, as the movements of the document go with it; clearing it brings nothing back. The
    /// statement answers no row when the document is not stored, or when a version other than
    /// zero is given and the stored document is not of it.
    /// </summary>
    internal SqlStatement SetDeletionMark(DocumentDefinition kind, Guid id, bool mark, long version = 0)
    {
        var sql = new SqlText();
        var posted = mark ? ", \"posted\" = false" : string.Empty;
        sql.Append($"UPDATE {kind.QuotedTableName} SET \"deletion_mark\" = {sql.Param(mark)}{posted}\nWHERE \"id\" = {sql.Param(id)}{OfVersion(sql, version)}");
        return sql.Build();
    }

    /// <summary>
    /// Whether a recorder names a stored document of one of the document kinds the register
    /// declares: what a write of a set reads first, in a store that checks references, where
    /// the register declares its recorders. In a store that keeps tenants the policy of every
    /// table leaves the rows of the other tenants out.
    /// </summary>
    /// <param name="register">The register of the set, which declares at least one document kind.</param>
    /// <param name="recorder">The recorder of the set.</param>
    /// <exception cref="InvalidOperationException">The register declares no document kind: a set of it takes any recorder.</exception>
    internal SqlStatement RecorderIsStored(RegisterDefinition register, Guid recorder)
    {
        if (register.Recorders.Count == 0)
        {
            throw new InvalidOperationException($"The register '{register.Name}' declares no document kind: a set of it takes any recorder.");
        }

        var sql = new SqlText();
        var parameter = sql.Param(recorder);
        sql.Append("SELECT ").Append(string.Join(" OR ", register.Recorders.Select(kind => $"EXISTS (SELECT 1 FROM {kind.QuotedTableName} WHERE \"id\" = {parameter})")));
        return sql.Build();
    }

    /// <summary>
    /// What refers to a document of the document kind: the records of every register which
    /// declares the kind, by their recorder, and for every field of a register, of a catalog and
    /// of a document kind which is a reference to it, how many records, elements or documents
    /// hold its id in that field. One row per field that holds at least one of them; nothing
    /// refers through the other fields. In a store that keeps tenants the policy of every table
    /// leaves the rows of the other tenants out.
    /// </summary>
    /// <param name="kind">The document kind of the document.</param>
    /// <param name="id">The id of the document.</param>
    private SqlStatement UsedBy(DocumentDefinition kind, Guid id)
    {
        var document = kind.DocumentType;

        // A register which declares the kind holds the id of its documents as their recorder, which is no reference field of the record class.
        var recorders = _model.Registers
            .Where(register => register.Recorders.Contains(kind))
            .Select(register => (Register: true, register.Name, PropertyName: "Recorder", Table: register.QuotedTableName, ColumnName: "recorder"));
        return UsedBy(ReferencesTo(document).Concat(recorders).ToList(), id);
    }

    // Every field of a register, of a catalog and of a document kind which is a reference to the class, with the table and the column that hold the id.
    private IEnumerable<(bool Register, string Name, string PropertyName, string Table, string ColumnName)> ReferencesTo(Type target) =>
        _model.Registers
            .SelectMany(register => register.Fields.Where(field => field.Reference == target),
                (register, field) => (Register: true, register.Name, field.PropertyName, Table: register.QuotedTableName, field.ColumnName))
            .Concat(_model.Catalogs.SelectMany(catalog => catalog.Requisites.Where(field => field.Reference == target),
                (catalog, field) => (Register: false, catalog.Name, field.PropertyName, Table: catalog.QuotedTableName, field.ColumnName)))
            .Concat(_model.Documents.SelectMany(kind => kind.Requisites.Where(field => field.Reference == target),
                (kind, field) => (Register: false, kind.Name, field.PropertyName, Table: kind.QuotedTableName, field.ColumnName)));

    /// <summary>
    /// Locks the number series of a document kind for the period of a date until the end of the
    /// transaction: the whole kind where the numbers are unique across it. The write reads the
    /// greatest number stored after the lock, so that two writes never take one number. The
    /// period is cut by PostgreSQL in the zone of the store, as the column is, and the key of
    /// the lock is the start of the period as a number of seconds, which no setting of the
    /// session changes.
    /// </summary>
    /// <param name="kind">The document kind with numbers whose series is locked.</param>
    /// <param name="date">The date of the document to number.</param>
    internal SqlStatement LockNumberSeries(DocumentDefinition kind, DateTimeOffset date)
    {
        var sql = new SqlText();

        // The tenant is the setting of the transaction: the series of one tenant do not wait for those of another.
        var tenant = _tenancy is null ? string.Empty : $" || '|' || coalesce({_tenancy.Value}::text, '')";
        var series = kind.HasPeriodicNumbers
            ? $"'doc.{kind.Name}|' || extract(epoch FROM {NumberPeriod(sql, kind, sql.Param(date))})::text"
            : $"'doc.{kind.Name}'";
        sql.Append($"SELECT pg_advisory_xact_lock(hashtextextended({series}{tenant}, 0))");
        return sql.Build();
    }

    /// <summary>
    /// The greatest number stored under a prefix in the period of a date, or no row when the
    /// period has none in the room the prefix leaves. The number is read backwards from the top
    /// of that room, by the index of the numbers. It can be of another form than the ones the
    /// library gives: the write checks it, and asks <see cref="GreatestExactNumbers"/> then.
    /// </summary>
    internal SqlStatement GreatestNumbers(DocumentDefinition kind, string prefix, DateTimeOffset date) =>
        Greatest(kind, prefix, date, exact: false);

    /// <summary>
    /// The greatest number stored under a prefix in the period of a date among the numbers of
    /// the form the library gives: the prefix and a number in all the remaining digits, or no
    /// row when there is none. The form is checked row by row, which makes the planner expect
    /// few rows and read the whole series: <see cref="GreatestNumbers"/> answers first, and this
    /// one only for what it found of another form.
    /// </summary>
    internal SqlStatement GreatestExactNumbers(DocumentDefinition kind, string prefix, DateTimeOffset date) =>
        Greatest(kind, prefix, date, exact: true);

    private SqlStatement Greatest(DocumentDefinition kind, string prefix, DateTimeOffset date, bool exact)
    {
        var sql = new SqlText();
        var conditions = new List<string>();
        if (kind.HasPeriodicNumbers)
        {
            conditions.Add($"\"stored\".\"number_period\" = {NumberPeriod(sql, kind, sql.Param(date))}");
        }

        var room = sql.Param(prefix);
        var length = kind.NumberLength;

        // The room a prefix leaves runs from the prefix and zeroes to the prefix and nines: no number of any other form stands below its lower bound.
        conditions.Add($"\"stored\".\"number\" >= {room} || repeat('0', {length} - char_length({room}))");
        conditions.Add($"\"stored\".\"number\" <= {room} || repeat('9', {length} - char_length({room}))");
        if (exact)
        {
            conditions.Add($"char_length(\"stored\".\"number\") = {length}");
            conditions.Add($"left(\"stored\".\"number\", char_length({room})) = {room}");
            conditions.Add($"substring(\"stored\".\"number\" from char_length({room}) + 1) ~ '^[0-9]+$'");
        }

        sql.Append($"SELECT \"stored\".\"number\"\nFROM {kind.QuotedTableName} \"stored\"\nWHERE {string.Join("\n  AND ", conditions)}\nORDER BY \"stored\".\"number\" DESC\nLIMIT 1");
        return sql.Build();
    }
}
