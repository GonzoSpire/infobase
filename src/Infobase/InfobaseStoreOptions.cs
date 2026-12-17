using Infobase.Metadata;
using Npgsql;

namespace Infobase;

/// <summary>
/// Settings of a <see cref="InfobaseStore"/>: the database, the time zone, the tenants, the check
/// of the references, the registers, the catalogs and the document kinds.
/// </summary>
public sealed partial class InfobaseStoreOptions
{
    private readonly InfobaseModelBuilder _model = new();

    internal string? ConnectionString { get; private set; }

    internal NpgsqlDataSource? DataSource { get; private set; }

    internal TimeZoneInfo TimeZone { get; private set; } = TimeZoneInfo.Local;

    internal InfobaseTenancy? Tenancy { get; private set; }

    internal bool ReferenceChecks { get; private set; }

    /// <summary>Collects the registers, the catalogs and the document kinds of the store.</summary>
    internal InfobaseModelBuilder Model => _model;

    /// <summary>The connection string of the PostgreSQL database with the tables of the registers.</summary>
    public InfobaseStoreOptions WithConnectionString(string connectionString)
    {
        ConnectionString = connectionString;
        return this;
    }

    /// <summary>The source of the connections of the store, to share it with the rest of the application.</summary>
    public InfobaseStoreOptions WithDataSource(NpgsqlDataSource dataSource)
    {
        DataSource = dataSource;
        return this;
    }

    /// <summary>
    /// The time zone in which the periods of records are rounded and in which the days, months
    /// and other intervals of the turnover tables are counted. The local time zone of the
    /// machine by default. It names the zone: its rules are those PostgreSQL keeps, which the
    /// store reads once from the server, as its SQL reads them on every statement.
    /// </summary>
    public InfobaseStoreOptions WithTimeZone(TimeZoneInfo timeZone)
    {
        TimeZone = timeZone;
        return this;
    }

    /// <summary>
    /// The store keeps tenants: the rows of one tenant are never seen or changed on behalf of
    /// another, which PostgreSQL enforces by the row-level security of every table. The tenant is
    /// the standard column <paramref name="column"/> of every table, which every key and index
    /// starts with; a record, an element and a document have no field for it. PostgreSQL fills the
    /// column from the setting <paramref name="setting"/> of the transaction, which the application
    /// sets before it reads or writes.
    /// </summary>
    /// <exception cref="InvalidOperationException">A name is not one PostgreSQL takes for it.</exception>
    public InfobaseStoreOptions WithTenancy(string column = "tenant_id", string setting = "infobase.tenant_id")
    {
        Tenancy = InfobaseTenancy.Create(column, setting);
        return this;
    }

    /// <summary>
    /// The store checks the references of what it writes. A reference is a dimension of a record,
    /// a requisite of an element or a requisite of a document of the type <see cref="Ref{TElement}"/>,
    /// and in such a store a write is refused when one of them names no stored element of its
    /// catalog or no stored document of its document kind: nothing is written to a register, and
    /// an element or a document is refused as a missing parent refuses an element. The recorder of
    /// a set of a register which declares its document kinds is read the same way: it has to name
    /// a stored document of one of them. Off by default: a store whose rows name elements and
    /// documents that are gone writes as it did, and every check reads the table. The empty
    /// reference and NULL name nothing, and pass.
    /// </summary>
    public InfobaseStoreOptions WithReferenceChecks()
    {
        ReferenceChecks = true;
        return this;
    }
}
