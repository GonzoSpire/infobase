using Npgsql;
using Infobase.Metadata;
using Infobase.Registers;

namespace Infobase;

/// <summary>
/// The store of an infobase: the data of one application and the sessions that read and write
/// them. One store serves the whole application. Today the infobase holds the registers, the
/// catalogs and the documents, with their model and their SQL.
/// </summary>
public sealed class InfobaseStore : IDisposable, IAsyncDisposable
{
    private readonly NpgsqlDataSource _dataSource;
    private readonly bool _ownsDataSource;

    // The rules of the time zone of the store as PostgreSQL keeps them. They are read once, by the first session which rounds
    // a period or by ReadTimeZoneAsync, and never again: a server whose tzdata changes under a store that runs is not seen.
    private RegisterZone? _zone;

    /// <param name="configure">The settings of the store. Exactly one of a connection string or a data source is required.</param>
    /// <exception cref="InvalidOperationException">
    /// The settings are incomplete, or a register, a catalog or a document kind cannot be stored.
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
        Sql = new InfobaseSqlBuilder(Model, TimeZone, () => Zone, Tenancy, ChecksReferences);
        _dataSource = options.DataSource ?? new NpgsqlDataSourceBuilder(options.ConnectionString!).Build();
        _ownsDataSource = options.DataSource is null;
    }

    /// <summary>The registers, the catalogs and the document kinds of the store.</summary>
    public InfobaseModel Model { get; }

    /// <summary>
    /// The time zone in which periods are rounded and intervals of the turnover tables are
    /// counted. It names the zone: its rules are those PostgreSQL keeps, which the store reads
    /// once and <see cref="ReadTimeZoneAsync"/> answers.
    /// </summary>
    public TimeZoneInfo TimeZone { get; }

    /// <summary>The tenancy of the store, or null when it keeps no tenants.</summary>
    public InfobaseTenancy? Tenancy { get; }

    /// <summary>The SQL of the registers, of the virtual tables, of the catalogs and of the documents.</summary>
    public InfobaseSqlBuilder Sql { get; }

    /// <summary>
    /// Whether the store checks the references of what it writes, as <c>WithReferenceChecks</c>
    /// asks: the session reads the references of a set of records, and the recorder of its set
    /// where the register declares its document kinds, before it writes.
    /// </summary>
    internal bool ChecksReferences { get; }

    /// <summary>
    /// The rules of the time zone of the store, as PostgreSQL keeps them. They are read from the
    /// server once, by the first read: the rounding of a period and the intervals of the turnover
    /// tables and of the totals are of one mind from then on, whatever the data of .NET says of
    /// the zone. A session of the store reads them by itself before it rounds a period; an
    /// application which builds through <see cref="Sql"/> a statement that rounds a moment, as
    /// <see cref="InfobaseSqlBuilder.Balance{T}"/> and <see cref="InfobaseSqlBuilder.BalanceAndTurnovers{T, TRow}"/>
    /// do, calls this first. The read walks the clock for the transitions of the zone, and takes
    /// about half a second: once for a store.
    /// </summary>
    /// <exception cref="NotSupportedException">PostgreSQL does not know the time zone of the store.</exception>
    public async Task<RegisterZone> ReadTimeZoneAsync(CancellationToken cancellationToken = default)
    {
        if (Volatile.Read(ref _zone) is not { } zone)
        {
            await using var connection = await _dataSource.OpenConnectionAsync(cancellationToken);
            zone = await ReadZoneAsync(connection, null, cancellationToken);
        }

        return zone;
    }

    /// <summary>
    /// The rules of the time zone of the store, once they are read: the rounding of a period counts in them.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// They are not read yet. A session reads them before it rounds a period; a statement built
    /// through <see cref="Sql"/> which rounds a moment needs <see cref="ReadTimeZoneAsync"/> first.
    /// </exception>
    internal RegisterZone Zone =>
        Volatile.Read(ref _zone)
            ?? throw new InvalidOperationException(
                $"The store has not read the rules of its time zone '{TimeZone.Id}' from PostgreSQL yet: a session reads them before "
                + "it rounds a period, and a statement which rounds a moment is built after ReadTimeZoneAsync.");

    /// <summary>
    /// The rules of the time zone of the store, read on the connection of a session, in its
    /// transaction when it has one, when they are not read yet. Two sessions which round a period
    /// at the same time may both read them: the server answers the same zone to both.
    /// </summary>
    internal async Task<RegisterZone> RequireTimeZoneAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, CancellationToken cancellationToken) =>
        Volatile.Read(ref _zone) ?? await ReadZoneAsync(connection, transaction, cancellationToken);

    /// <summary>Gives a store the rules of its zone as a read of them answers: a test which builds many stores gives them the zone read once.</summary>
    internal void SetZone(RegisterZone zone) => Volatile.Write(ref _zone, zone);

    private async Task<RegisterZone> ReadZoneAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, CancellationToken cancellationToken)
    {
        var zone = await ZoneReader.ReadAsync(Sql.TimeZoneId, new NpgsqlZoneOracle(Sql, connection, transaction), cancellationToken);
        Volatile.Write(ref _zone, zone);
        return zone;
    }

    /// <summary>
    /// Creates the schemas and the tables of the registers, the catalogs and the document kinds
    /// where they do not exist yet, with the row-level security of their tenants when the store
    /// keeps them. Adds nothing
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
