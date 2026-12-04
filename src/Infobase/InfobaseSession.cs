using System.Data;
using Npgsql;

namespace Infobase;

/// <summary>
/// One connection to a store through which record sets are written and virtual tables are read.
/// A write runs in the transaction of the session; without one, every write opens and commits
/// its own. A session over the connection of the caller owns neither the connection nor its
/// transaction.
/// </summary>
public sealed partial class InfobaseSession : IAsyncDisposable
{
    private readonly InfobaseStore _store;
    private readonly bool _ownsConnection;
    private bool _ownsTransaction;
    private bool _disposed;

    internal InfobaseSession(NpgsqlConnection connection, InfobaseStore store, bool ownsConnection = true, NpgsqlTransaction? transaction = null)
    {
        Connection = connection;
        _store = store;
        _ownsConnection = ownsConnection;
        Transaction = transaction;
    }

    /// <summary>The connection of the session, or that of the caller. The application may use it for its own commands.</summary>
    public NpgsqlConnection Connection { get; }

    /// <summary>
    /// The transaction of the session, when there is one: that of the caller when the session was
    /// opened over it, else one the session opened.
    /// </summary>
    public NpgsqlTransaction? Transaction { get; private set; }

    /// <summary>Opens a transaction for the next writes; the application commits it itself.</summary>
    public async Task BeginTransactionAsync(
        IsolationLevel isolationLevel = IsolationLevel.ReadCommitted,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (Transaction is not null)
        {
            throw new InvalidOperationException("The session already has a transaction.");
        }

        Transaction = await Connection.BeginTransactionAsync(isolationLevel, cancellationToken);
        _ownsTransaction = true;
    }

    /// <summary>Commits the transaction of the session, which is one it opened.</summary>
    /// <exception cref="InvalidOperationException">The session has no transaction, or the transaction is the caller's.</exception>
    public async Task CommitAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var transaction = Transaction ?? throw new InvalidOperationException("The session has no transaction to commit.");
        RequireOwnTransaction();
        await transaction.CommitAsync(cancellationToken);
        Transaction = null;
        _ownsTransaction = false;
    }

    /// <summary>
    /// Rolls the transaction of the session back, which is one it opened. Does nothing when there
    /// is none.
    /// </summary>
    /// <exception cref="InvalidOperationException">The transaction is the caller's.</exception>
    public async Task RollbackAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var transaction = Transaction;
        if (transaction is null)
        {
            return;
        }

        RequireOwnTransaction();
        await transaction.RollbackAsync(cancellationToken);
        Transaction = null;
        _ownsTransaction = false;
    }

    /// <summary>
    /// Runs a statement of the store and reads its rows into objects: into the record class by
    /// the columns of its register, into an element class by the columns of its catalog, and
    /// into any other class by column name.
    /// </summary>
    /// <exception cref="InvalidOperationException">The store keeps tenants and the session has no transaction.</exception>
    public async Task<IReadOnlyList<TRow>> QueryAsync<TRow>(SqlStatement statement, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        RequireTransaction();
        await using var command = statement.ToCommand(Connection, Transaction);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await Materializer.ReadAsync<TRow>(reader, _store.Model.Mapped(typeof(TRow)), cancellationToken);
    }

    /// <summary>
    /// Closes the connection of the session when it is its own; a transaction of the session that
    /// is still open rolls back with it. The connection and the transaction of the caller are
    /// left to the caller.
    /// </summary>
    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        // A transaction that is still open rolls back with the connection.
        Transaction = null;
        if (_ownsConnection)
        {
            await Connection.DisposeAsync();
        }
    }

    /// <summary>
    /// A store that keeps tenants reads and writes in a transaction alone: the tenant of a session
    /// is the setting of its transaction, and without one nothing would be read and nothing written.
    /// </summary>
    private void RequireTransaction()
    {
        if (_store.Tenancy is not null && Transaction is null)
        {
            throw new InvalidOperationException(
                $"The store keeps tenants and the session has no transaction: open it over the transaction of the caller, "
                + $"which sets '{_store.Tenancy.SettingName}', or begin one with BeginTransactionAsync and set the setting on the connection.");
        }
    }

    private void RequireOwnTransaction()
    {
        if (!_ownsTransaction)
        {
            throw new InvalidOperationException(
                "The transaction is the caller's: a session commits and rolls back a transaction it opened alone.");
        }
    }
}
