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

        Model = options.Model.Build(options.Tenancy);
        TimeZone = options.TimeZone;
        Tenancy = Model.Tenancy;
        ChecksReferences = options.ReferenceChecks;
        Sql = new InfobaseSqlBuilder(Model, TimeZone, Tenancy, ChecksReferences);
        _dataSource = options.DataSource ?? new NpgsqlDataSourceBuilder(options.ConnectionString!).Build();
        _ownsDataSource = options.DataSource is null;
    }

    /// <summary>The registers and the catalogs of the store.</summary>
    public InfobaseModel Model { get; }

    /// <summary>The time zone in which periods are rounded and intervals of the turnover tables are counted.</summary>
    public TimeZoneInfo TimeZone { get; }

    /// <summary>The tenancy of the store, or null when it keeps no tenants.</summary>
    public InfobaseTenancy? Tenancy { get; }

    /// <summary>The SQL of the registers, of the virtual tables and of the catalogs.</summary>
    public InfobaseSqlBuilder Sql { get; }

    /// <summary>
    /// Whether the store checks the references of what it writes, as <c>WithReferenceChecks</c>
    /// asks: the session reads the references of a set of records before it writes.
    /// </summary>
    internal bool ChecksReferences { get; }

    /// <summary>
    /// Creates the schemas and the tables of the registers and the catalogs where they do not exist
    /// yet, with the row-level security of their tenants when the store keeps them. Adds nothing
    /// to a table that exists. In a store that keeps no tenants it writes the predefined elements
    /// that are absent, as <see cref="InfobaseSession.WritePredefinedAsync"/> does; in a store that
    /// keeps tenants they are rows of a tenant, and the application writes them when it creates one.
    /// A catalog that declares predefined elements on a table made before their column, which nothing
    /// adds to a table, is refused by PostgreSQL until the application adds the column: the script
    /// then makes the index of the names itself.
    /// </summary>
    /// <exception cref="Infobase.Catalogs.CatalogWriteException">
    /// In a store that keeps no tenants, a predefined element is refused where the write of a set
    /// refuses one: an element of the application holds the id or the code of a declaration already.
    /// The script stays written, and the write is tried again when what is held is gone.
    /// </exception>
    public async Task EnsureCreatedAsync(CancellationToken cancellationToken = default)
    {
        await using (var connection = await _dataSource.OpenConnectionAsync(cancellationToken))
        await using (var transaction = await connection.BeginTransactionAsync(cancellationToken))
        await using (var command = new NpgsqlCommand(Sql.CreateScript(), connection, transaction))
        {
            await command.ExecuteNonQueryAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }

        if (Tenancy is null && Model.Catalogs.Any(catalog => catalog.HasPredefined))
        {
            await using var session = await OpenSessionAsync(cancellationToken);
            await session.WritePredefinedAsync(cancellationToken);
        }
    }

    /// <summary>
    /// Opens a connection of the store for a session. In a store that keeps tenants the session
    /// reads and writes in a transaction alone: begin one and set the tenant on the connection.
    /// </summary>
    public async Task<InfobaseSession> OpenSessionAsync(CancellationToken cancellationToken = default) =>
        new(await _dataSource.OpenConnectionAsync(cancellationToken), this, ownsConnection: true);

    /// <summary>
    /// Opens a session over the connection of the caller, in its transaction when there is one.
    /// The session owns nothing of them: it neither opens nor closes the connection, and it opens,
    /// commits and rolls back no transaction. A store that keeps tenants reads and writes in the
    /// transaction of the caller alone, where its setting holds the tenant.
    /// </summary>
    /// <param name="connection">The connection of the caller, on which its commands run too.</param>
    /// <param name="transaction">The transaction of the caller on the connection, when there is one.</param>
    /// <exception cref="InvalidOperationException">The transaction is open on another connection.</exception>
    public Task<InfobaseSession> OpenSessionAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction = null)
    {
        if (transaction?.Connection is { } owner && owner != connection)
        {
            throw new InvalidOperationException(
                "The transaction is open on another connection: a session reads and writes on the connection of its transaction.");
        }

        return Task.FromResult(new InfobaseSession(connection, this, ownsConnection: false, transaction));
    }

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
