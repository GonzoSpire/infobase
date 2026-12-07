using Infobase.Metadata;
using Infobase.Registers;

namespace Infobase;

/// <summary>
/// SQL of the registers and the catalogs of a store: their tables, the record sets and the
/// virtual tables of the registers, and the elements of the catalogs. The statements are public,
/// so an application can run them its own way (Dapper, EF Core). In a store that keeps tenants
/// every table starts with the column of the tenant, every key and index with it too, and the
/// script secures the rows of every table.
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
    /// Creates the schema <c>reg</c> and the table and the indexes of every register, and the
    /// schema <c>cat</c> and those of every catalog. The part of the catalogs comes only when the
    /// model has one. In a store that keeps tenants every table gets its column, and its
    /// row-level security. Every table of a catalog gets the column of the names of its predefined
    /// elements, and a catalog that declares some gets the unique index on it. Safe to run again,
    /// with one exception: on a table made before that column, which nothing alters, the script of
    /// a catalog that declares predefined elements is refused until the application adds the column.
    /// </summary>
    public string CreateScript() => RegisterScript() + CatalogScript();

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
