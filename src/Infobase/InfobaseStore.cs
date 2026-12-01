using Npgsql;
using Infobase.Metadata;

namespace Infobase;

/// <summary>
/// The store of an infobase: the data of one application and the sessions that read and write
/// them. One store serves the whole application. Today the infobase holds the registers and the
/// catalogs, with their model and their SQL.
/// </summary>
public sealed class InfobaseStore : IDisposable, IAsyncDisposable
{
    private readonly NpgsqlDataSource _dataSource;
    private readonly bool _ownsDataSource;

    /// <param name="configure">The settings of the store. Exactly one of a connection string or a data source is required.</param>
    /// <exception cref="InvalidOperationException">
    /// The settings are incomplete, or a register or a catalog cannot be stored.
    /// </exception>
    public InfobaseStore(Action<InfobaseStoreOptions> configure)
    {
        var options = new InfobaseStoreOptions();
        configure(options);
        if ((options.ConnectionString is null) == (options.DataSource is null))
        {
            throw new InvalidOperationException("Set exactly one of a connection string or a data source for the store.");
        }

        Model = options.Model.Build();
        TimeZone = options.TimeZone;
        Sql = new InfobaseSqlBuilder(Model, TimeZone);
        _dataSource = options.DataSource ?? new NpgsqlDataSourceBuilder(options.ConnectionString!).Build();
        _ownsDataSource = options.DataSource is null;
    }

    /// <summary>The registers and the catalogs of the store.</summary>
    public InfobaseModel Model { get; }

    /// <summary>The time zone in which periods are rounded and intervals of the turnover tables are counted.</summary>
    public TimeZoneInfo TimeZone { get; }

    /// <summary>The SQL of the registers, of the virtual tables and of the catalogs.</summary>
    public InfobaseSqlBuilder Sql { get; }

    /// <summary>Creates the schemas and the tables of the registers and the catalogs where they do not exist yet.</summary>
    public async Task EnsureCreatedAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = await _dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        await using var command = new NpgsqlCommand(Sql.CreateScript(), connection, transaction);
        await command.ExecuteNonQueryAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    /// <summary>Opens a connection for a session.</summary>
    public async Task<InfobaseSession> OpenSessionAsync(CancellationToken cancellationToken = default) =>
        new(await _dataSource.OpenConnectionAsync(cancellationToken), this);

    /// <summary>Closes the connections of the store. A data source passed to the store stays open.</summary>
    public void Dispose()
    {
        if (_ownsDataSource)
        {
            _dataSource.Dispose();
        }
    }

    /// <summary>Closes the connections of the store. A data source passed to the store stays open.</summary>
    public async ValueTask DisposeAsync()
    {
        if (_ownsDataSource)
        {
            await _dataSource.DisposeAsync();
        }
    }
}
