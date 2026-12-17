using System.Linq.Expressions;
using Infobase.Catalogs;
using Infobase.Documents;
using Infobase.Metadata;
using Infobase.Registers;

namespace Infobase;

/// <summary>
/// SQL of the registers, the catalogs and the document kinds of a store: their tables, the
/// record sets and the virtual tables of the registers, the elements of the catalogs and the
/// documents. The statements are public, so an application can run them its own way (Dapper,
/// EF Core). In a store that keeps tenants every table starts with the column of the tenant,
/// every key and index with it too, and the script secures the rows of every table.
/// </summary>
public sealed partial class InfobaseSqlBuilder
{
    private readonly InfobaseModel _model;
    private readonly Func<RegisterZone> _zone;
    private readonly string _timeZoneId;
    private readonly InfobaseTenancy? _tenancy;
    private readonly bool _checkReferences;

    internal InfobaseSqlBuilder(InfobaseModel model, TimeZoneInfo timeZone, Func<RegisterZone> zone, InfobaseTenancy? tenancy, bool checkReferences)
    {
        _model = model;
        _timeZoneId = ToIanaId(timeZone);
        _zone = zone;
        _tenancy = tenancy;
        _checkReferences = checkReferences;
    }

    /// <summary>
    /// Creates the schema <c>reg</c> and the table and the indexes of every register, the schema
    /// <c>cat</c> and those of every catalog, and the schema <c>doc</c> and those of every
    /// document kind. The parts of the catalogs and of the document kinds come only when the
    /// model has one. In a store that keeps tenants every table gets its column, and its
    /// row-level security. Every table of a catalog gets the column of the names of its predefined
    /// elements, and a catalog that declares some gets the unique index on it. Safe to run again,
    /// with one exception: on a table made before that column, which nothing alters, the script of
    /// a catalog that declares predefined elements is refused until the application adds the column.
    /// </summary>
    public string CreateScript() => RegisterScript() + CatalogScript() + DocumentScript();

    /// <summary>
    /// The element of a catalog or the document of a document kind with the id, with every
    /// column the catalog or the document kind stores.
    /// </summary>
    /// <typeparam name="T">Element class of the catalog or document class of the document kind.</typeparam>
    /// <param name="id">Id of the element or of the document.</param>
    /// <exception cref="InvalidOperationException">The class is neither an element class of a catalog nor a document class of a document kind of the store.</exception>
    public SqlStatement Get<T>(Guid id)
        where T : class =>
        _model.Mapped(typeof(T)) switch
        {
            CatalogDefinition catalog => Get(catalog, id),
            DocumentDefinition kind => Get(kind, id),
            _ => throw InfobaseModel.NotAnObject(typeof(T)),
        };

    /// <summary>
    /// The stored elements of a catalog or the documents of a document kind that match a
    /// condition, in the order of the catalog or of the document kind; a page of them when an
    /// offset or a limit is given.
    /// </summary>
    /// <typeparam name="T">Element class of the catalog or document class of the document kind.</typeparam>
    /// <param name="condition">The condition of the elements or of the documents; null answers every row.</param>
    /// <param name="offset">How many rows are left out before the first one answered.</param>
    /// <param name="limit">How many rows are answered at most; null answers every row.</param>
    /// <exception cref="InvalidOperationException">The class is neither an element class of a catalog nor a document class of a document kind of the store.</exception>
    /// <exception cref="NotSupportedException">The condition cannot be translated.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The offset or the limit is negative.</exception>
    public SqlStatement Select<T>(Expression<Func<T, bool>>? condition = null, int offset = 0, int? limit = null)
        where T : class
    {
        var type = typeof(T);
        return Query(_model.ObjectType(type), condition is null ? [] : [condition], [], offset, limit);
    }

    /// <summary>
    /// What refers to an element of a catalog or to a document of a document kind: for every
    /// field of a register, of a catalog and of a document kind which is a reference to it, how
    /// many records, elements or documents hold its id in that field; for a document, also the
    /// records of every register which declares its document kind, by their recorder. One row per
    /// field that holds at least one of them; nothing refers through the other fields.
    /// </summary>
    /// <typeparam name="T">Element class of the catalog or document class of the document kind.</typeparam>
    /// <param name="id">The id of the element or of the document.</param>
    /// <exception cref="InvalidOperationException">The class is neither an element class of a catalog nor a document class of a document kind of the store.</exception>
    public SqlStatement UsedBy<T>(Guid id)
        where T : class =>
        _model.Mapped(typeof(T)) switch
        {
            CatalogDefinition catalog => UsedBy(catalog, id),
            DocumentDefinition kind => UsedBy(kind, id),
            _ => throw InfobaseModel.NotAnObject(typeof(T)),
        };

    private static string ToIanaId(TimeZoneInfo timeZone)
    {
        if (timeZone.HasIanaId)
        {
            return timeZone.Id;
        }

        if (TimeZoneInfo.TryConvertWindowsIdToIanaId(timeZone.Id, out var ianaId))
        {
            return ianaId;
        }

        if (timeZone.BaseUtcOffset == TimeSpan.Zero && !timeZone.SupportsDaylightSavingTime)
        {
            return "UTC";
        }

        throw new NotSupportedException(
            $"The time zone '{timeZone.Id}' has no IANA id, which PostgreSQL needs to count days and months of the turnover tables and to answer the rules of the zone.");
    }

    /// <summary>The IANA id PostgreSQL knows the time zone of the store by.</summary>
    internal string TimeZoneId => _timeZoneId;

    /// <summary>
    /// The offset of the time zone of the store at every instant of an array, by the rules
    /// PostgreSQL keeps: a row per instant, with the instant in seconds of the Unix epoch and its
    /// offset east of UTC in seconds. The rows come back in no order of the array.
    /// </summary>
    internal SqlStatement ZoneOffsets(IReadOnlyCollection<long> seconds)
    {
        var sql = new SqlText();
        var zone = sql.Param(_timeZoneId);
        var array = sql.ParamArray(typeof(long), seconds.Select(second => (object?)second).ToList());
        return sql.Append($"SELECT \"source\".\"at\", {ZoneOffset("\"source\".\"at\"", zone)}\nFROM unnest({array}) AS \"source\" (\"at\")").Build();
    }

    /// <summary>
    /// Where the offset of the time zone of the store changes in a range, by the rules PostgreSQL
    /// keeps: the start and the end of every step of <paramref name="step"/> seconds in which the
    /// offset differs, with the two offsets, and first of all the start of the range itself. The
    /// instants are in seconds of the Unix epoch.
    /// </summary>
    internal SqlStatement ZoneChanges(long from, long to, long step)
    {
        var sql = new SqlText();
        var zone = sql.Param(_timeZoneId);
        var start = sql.Param(from);
        var end = sql.Param(to);
        var interval = sql.Param(step);
        var next = $"LEAST(\"step\".\"at\" + {interval}, {end})";
        return sql.Append($"""
            SELECT "step"."at", {next}, {ZoneOffset("\"step\".\"at\"", zone)}, {ZoneOffset(next, zone)}
            FROM generate_series({start}, {end} - 1, {interval}) AS "step" ("at")
            WHERE {ZoneOffset("\"step\".\"at\"", zone)} <> {ZoneOffset(next, zone)}
            UNION ALL
            SELECT {start}, {start}, {ZoneOffset(start, zone)}, {ZoneOffset(start, zone)}
            ORDER BY 2
            """).Build();
    }

    // The offset of the zone at an instant in seconds of the Unix epoch: its wall clock, read as if it were UTC, less the instant itself.
    private static string ZoneOffset(string seconds, string zone) =>
        $"CAST(EXTRACT(EPOCH FROM ((TIMESTAMPTZ 'epoch' + {seconds} * INTERVAL '1 second') AT TIME ZONE {zone})) "
        + $"- EXTRACT(EPOCH FROM (TIMESTAMPTZ 'epoch' + {seconds} * INTERVAL '1 second')) AS integer)";

    /// <summary>The columns with the tenant of the store in front, when it keeps tenants.</summary>
    private List<string> WithTenant(IEnumerable<string> columns) =>
        _tenancy is null ? [.. columns] : [_tenancy.ColumnName, .. columns];

    /// <summary>
    /// The value of the column of the tenant at the head of a list of a SELECT, with its comma;
    /// nothing when the store keeps no tenants.
    /// </summary>
    private string TenantValue => _tenancy is null ? string.Empty : _tenancy.Value + ", ";

    /// <summary>
    /// Enables and forces the row-level security of a table and creates its policy of the tenant:
    /// a row is seen and changed in the transaction of its tenant alone. CREATE POLICY has no IF
    /// NOT EXISTS, so the policy is created when no policy of its name is on the table: a run of
    /// the script again keeps the policy the application put in its place.
    /// </summary>
    private string RowSecurity(string schema, string table)
    {
        var target = $"{Naming.Quote(schema)}.{Naming.Quote(table)}";
        var policy = Naming.Quote(InfobaseTenancy.PolicyName);
        return $"ALTER TABLE {target} ENABLE ROW LEVEL SECURITY;\n"
            + $"ALTER TABLE {target} FORCE ROW LEVEL SECURITY;\n"
            + "DO $infobase$\nBEGIN\n"
            + $"    IF NOT EXISTS (SELECT 1 FROM pg_policies WHERE schemaname = '{schema}' AND tablename = '{table}' AND policyname = '{InfobaseTenancy.PolicyName}') THEN\n"
            + $"        CREATE POLICY {policy} ON {target} USING ({_tenancy!.BelongsToTenant});\n"
            + "    END IF;\n"
            + "END\n$infobase$;";
    }
}
