using System.Data;
using Npgsql;

namespace Infobase;

/// <summary>
/// One connection to a store through which record sets are written and virtual tables are read.
/// A write runs in the transaction of the session; without one, every write opens and commits
/// its own.
/// </summary>
public sealed partial class InfobaseSession : IAsyncDisposable
{
    private readonly InfobaseStore _store;
    private bool _disposed;

    internal InfobaseSession(NpgsqlConnection connection, InfobaseStore store)
    {
        Connection = connection;
        _store = store;
    }

    /// <summary>The connection of the session. The application may use it for its own commands.</summary>
    public NpgsqlConnection Connection { get; }

    /// <summary>The transaction of the session, when one is open.</summary>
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
    }

    /// <summary>Commits the transaction of the session.</summary>
    public async Task CommitAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var transaction = Transaction ?? throw new InvalidOperationException("The session has no transaction to commit.");
        await transaction.CommitAsync(cancellationToken);
        Transaction = null;
    }

    /// <summary>Rolls the transaction of the session back. Does nothing when there is none.</summary>
    public async Task RollbackAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var transaction = Transaction;
        if (transaction is null)
        {
            return;
        }

        await transaction.RollbackAsync(cancellationToken);
        Transaction = null;
    }

    /// <summary>
    /// Runs a statement of the store and reads its rows into objects: into the record class by
    /// the columns of its register, into an element class by the columns of its catalog, and
    /// into any other class by column name.
    /// </summary>
    public async Task<IReadOnlyList<TRow>> QueryAsync<TRow>(SqlStatement statement, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        await using var command = statement.ToCommand(Connection, Transaction);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await Materializer.ReadAsync<TRow>(reader, _store.Model.Mapped(typeof(TRow)), cancellationToken);
    }

    /// <summary>Closes the connection of the session. A transaction that is still open rolls back.</summary>
    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        // A transaction that is still open rolls back with the connection.
        Transaction = null;
        await Connection.DisposeAsync();
    }
}
