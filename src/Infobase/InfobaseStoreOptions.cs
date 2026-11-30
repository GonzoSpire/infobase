using System.Reflection;
using Npgsql;
using Infobase.Metadata;

namespace Infobase;

/// <summary>Settings of a <see cref="InfobaseStore"/>: the database, the time zone and the registers.</summary>
public sealed class InfobaseStoreOptions
{
    private readonly InfobaseModelBuilder _registers = new();

    internal string? ConnectionString { get; private set; }

    internal NpgsqlDataSource? DataSource { get; private set; }

    internal TimeZoneInfo TimeZone { get; private set; } = TimeZoneInfo.Local;

    internal InfobaseModelBuilder Registers => _registers;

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

    /// <summary>Adds the register of a record class marked with its register attribute.</summary>
    public InfobaseStoreOptions Register<T>()
        where T : InformationRecord
    {
        _registers.Register<T>();
        return this;
    }

    /// <summary>Adds the register of a record class marked with its register attribute.</summary>
    public InfobaseStoreOptions Register(Type recordType)
    {
        _registers.Register(recordType);
        return this;
    }

    /// <summary>Adds every marked record class of an assembly.</summary>
    public InfobaseStoreOptions RegisterFrom(Assembly assembly)
    {
        _registers.RegisterFrom(assembly);
        return this;
    }
}
