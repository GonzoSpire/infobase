using Infobase.Metadata;
using Npgsql;

namespace Infobase;

/// <summary>
/// Settings of a <see cref="InfobaseStore"/>: the database, the time zone, the registers and the
/// catalogs.
/// </summary>
public sealed partial class InfobaseStoreOptions
{
    private readonly InfobaseModelBuilder _model = new();

    internal string? ConnectionString { get; private set; }

    internal NpgsqlDataSource? DataSource { get; private set; }

    internal TimeZoneInfo TimeZone { get; private set; } = TimeZoneInfo.Local;

    /// <summary>Collects the registers and the catalogs of the store.</summary>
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
    /// machine by default.
    /// </summary>
    public InfobaseStoreOptions WithTimeZone(TimeZoneInfo timeZone)
    {
        TimeZone = timeZone;
        return this;
    }
}
