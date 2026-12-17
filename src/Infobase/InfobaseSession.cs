using System.Data;
using System.Linq.Expressions;
using Infobase.Catalogs;
using Infobase.Documents;
using Infobase.Metadata;
using Npgsql;

namespace Infobase;

/// <summary>
/// One connection to a store through which record sets are written and virtual tables are read,
/// and elements of catalogs and documents are written and read. A write runs in the transaction
/// of the session; without one, every write opens and commits its own. A session over the
/// connection of the caller owns neither the connection nor its transaction.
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
    /// the columns of its register, into an element class by the columns of its catalog, into a
    /// document class by the columns of its document kind, and into any other class by column name.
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
    /// Inserts an element of a catalog or a document of a document kind. An object without an id
    /// gets one before the statement, and the version of its row is set on the object after it.
    /// In a catalog with autonumbering an element written without a code gets the next one of
    /// its code series, and a document written without a number gets the next one of the period
    /// of its date when its document kind has numbers: the prefix of the object and a number in
    /// all the remaining digits, set on the object. An element is never inserted predefined: a
    /// predefined element comes from its declaration, by <see cref="WritePredefinedAsync"/>. A
    /// document is never inserted posted, whatever the object says: <see cref="PostAsync(Posting, CancellationToken)"/>
    /// posts it. The statement itself checks the parent and the owner of an element, so nothing
    /// is written when the parent is missing, is no group where only a group can stand above,
    /// is of another owner, is the element itself or below it, or when the owner is missing. In
    /// a store that checks references a requisite which is a reference is checked the same way:
    /// nothing is written while it names no stored element of its catalog or no stored document
    /// of its document kind.
    /// </summary>
    /// <typeparam name="T">Element class of the catalog or document class of the document kind.</typeparam>
    /// <param name="element">The element or the document to insert. Its standard attributes the catalog or the document kind does not store are left out.</param>
    /// <param name="cancellationToken">Cancels the insert.</param>
    /// <exception cref="ArgumentNullException"><paramref name="element"/> is null.</exception>
    /// <exception cref="InvalidOperationException">
    /// The class is neither an element class of a catalog nor a document class of a document kind of the store.
    /// Nothing is written: the catalog has a code and the code of an element is empty or too
    /// long, the document kind has numbers and the number of a document is empty or too long,
    /// the description is too long, an owned catalog has an element without an owner, a
    /// document has no date, the id is already stored, the code or the number is not unique,
    /// the parent or the owner cannot stand above the element, or a requisite which is a
    /// reference names no stored element or document. The prefix of the code or of the number
    /// leaves no digit, or no number is left under it. The object is to be numbered in a
    /// transaction of another isolation level than ReadCommitted.
    /// </exception>
    public async Task InsertAsync<T>(T element, CancellationToken cancellationToken = default)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(element);
        switch (_store.Model.Mapped(typeof(T)))
        {
            case CatalogDefinition catalog:
                await InsertElementAsync(catalog, (CatalogElement)(object)element, cancellationToken);
                break;
            case DocumentDefinition kind:
                await InsertDocumentAsync(kind, (Document)(object)element, cancellationToken);
                break;
            default:
                throw InfobaseModel.NotAnObject(typeof(T));
        }
    }

    /// <summary>
    /// Updates a stored element of a catalog or a stored document of a document kind with what
    /// the object says: an element with its code, its description, its parent, its owner and its
    /// requisites; a document with its number, its date and its requisites. The kind of an
    /// element stays, a predefined element stays predefined, and the deletion mark of either
    /// stays, as does <c>Posted</c> of a document. The object carries the version it was read
    /// with, and nothing is written when the stored row is of another version: it was changed by
    /// another session, and the object is to be read again. The version of the written row is
    /// set on the object after it. The statement itself checks the parent and the owner of an
    /// element as an insert does, and, in a store that checks references, that every requisite
    /// which is a reference names a stored element or document.
    /// </summary>
    /// <typeparam name="T">Element class of the catalog or document class of the document kind.</typeparam>
    /// <param name="element">The element or the document as it is to be stored, as it was read. Its standard attributes the catalog or the document kind does not store are left out.</param>
    /// <param name="cancellationToken">Cancels the update.</param>
    /// <exception cref="ArgumentNullException"><paramref name="element"/> is null.</exception>
    /// <exception cref="InvalidOperationException">
    /// The class is neither an element class of a catalog nor a document class of a document kind of the store.
    /// Nothing is written: the object has no id or no version, as it was not read, it is not
    /// stored or was changed since it was read, its kind would change, its code or its number
    /// is empty or too long, its description is too long, a document has no date, its owner
    /// would change while elements or groups of another owner are under it, the code or the
    /// number is not unique, the parent or the owner cannot stand above it, or a requisite
    /// which is a reference names no stored element or document.
    /// </exception>
    public async Task UpdateAsync<T>(T element, CancellationToken cancellationToken = default)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(element);
        switch (_store.Model.Mapped(typeof(T)))
        {
            case CatalogDefinition catalog:
                await UpdateElementAsync(catalog, (CatalogElement)(object)element, cancellationToken);
                break;
            case DocumentDefinition kind:
                await UpdateDocumentAsync(kind, (Document)(object)element, cancellationToken);
                break;
            default:
                throw InfobaseModel.NotAnObject(typeof(T));
        }
    }

    /// <summary>
    /// Deletes an element of a catalog or a document of a document kind. An element is deleted
    /// with nothing under it: in a hierarchy, an element with elements or groups under it is not
    /// deleted, as in 1C:Enterprise; the elements of the catalogs the catalog owns go with it,
    /// and of those they own; a predefined element is never deleted, and neither is an element
    /// that owns one in the catalogs it owns. The movements of a document go with it, from every
    /// register which declares its document kind, and the totals of a register that keeps them
    /// are corrected. What refers to the element or the document elsewhere is not looked at, as
    /// a deletion in the code of 1C:Enterprise does not: <see cref="UsedByAsync{T}(Guid, CancellationToken)"/>
    /// answers what refers to it, and the application decides whether to delete it. A version
    /// other than zero makes the delete refuse the row when the stored one is of another
    /// version, as an update does.
    /// </summary>
    /// <typeparam name="T">Element class of the catalog or document class of the document kind.</typeparam>
    /// <param name="id">Id of the element or of the document.</param>
    /// <param name="version">The version of the element or of the document as it was read, or zero not to check it.</param>
    /// <param name="cancellationToken">Cancels the delete.</param>
    /// <exception cref="InvalidOperationException">
    /// The class is neither an element class of a catalog nor a document class of a document kind of the store.
    /// Nothing is deleted: the element is not stored or is of another version, it is predefined,
    /// it owns a predefined element, or it has elements or groups under it; or the document is
    /// not stored or is of another version.
    /// </exception>
    public Task DeleteAsync<T>(Guid id, long version = 0, CancellationToken cancellationToken = default)
        where T : class =>
        _store.Model.Mapped(typeof(T)) switch
        {
            CatalogDefinition catalog => DeleteElementAsync(catalog, id, version, cancellationToken),
            DocumentDefinition kind => DeleteDocumentAsync(kind, id, version, cancellationToken),
            _ => throw InfobaseModel.NotAnObject(typeof(T)),
        };

    /// <summary>
    /// Marks an element of a catalog or a document of a document kind for deletion, or clears
    /// the mark. For an element, everything under it in a hierarchy gets the same mark, and so
    /// do the elements of the catalogs owned by the element and by everything under it, and of
    /// those they own, as in 1C:Enterprise; a predefined element is never marked, and neither is
    /// an element whose mark would reach one. For a document, setting the mark takes the
    /// movements of the document from every register which declares its document kind, with the
    /// totals of a register that keeps them corrected, and clears <c>Posted</c>: a marked
    /// document is not posted, and posting it is refused until the mark is cleared. Clearing the
    /// mark brings nothing back: the document is posted again to write its movements. A marked
    /// element or document is read like any other. A version other than zero makes the mark
    /// refuse the row when the stored one is of another version, as an update does.
    /// </summary>
    /// <typeparam name="T">Element class of the catalog or document class of the document kind.</typeparam>
    /// <param name="id">Id of the element or of the document.</param>
    /// <param name="mark">True sets the mark, false clears it.</param>
    /// <param name="version">The version of the element or of the document as it was read, or zero not to check it.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <exception cref="InvalidOperationException">
    /// The class is neither an element class of a catalog nor a document class of a document kind of the store.
    /// Nothing is changed: the element is not stored or is of another version, it is predefined,
    /// or a predefined element is under it or among the elements of the catalogs it owns; or
    /// the document is not stored or is of another version.
    /// </exception>
    public Task SetDeletionMarkAsync<T>(Guid id, bool mark = true, long version = 0, CancellationToken cancellationToken = default)
        where T : class =>
        _store.Model.Mapped(typeof(T)) switch
        {
            CatalogDefinition catalog => SetElementDeletionMarkAsync(catalog, id, mark, version, cancellationToken),
            DocumentDefinition kind => SetDocumentDeletionMarkAsync(kind, id, mark, version, cancellationToken),
            _ => throw InfobaseModel.NotAnObject(typeof(T)),
        };

    /// <summary>
    /// The element of a catalog or the document of a document kind with the id, or null when
    /// there is none, with every column the catalog or the document kind stores. A marked
    /// element, a marked document and an unposted document are answered like any other.
    /// </summary>
    /// <typeparam name="T">Element class of the catalog or document class of the document kind.</typeparam>
    /// <param name="id">Id of the element or of the document.</param>
    /// <param name="cancellationToken">Cancels the reading.</param>
    /// <exception cref="InvalidOperationException">
    /// The class is neither an element class of a catalog nor a document class of a document kind of the store,
    /// or the store keeps tenants and the session has no transaction.
    /// </exception>
    public async Task<T?> GetAsync<T>(Guid id, CancellationToken cancellationToken = default)
        where T : class
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return (await QueryAsync<T>(_store.Sql.Get<T>(id), cancellationToken)).FirstOrDefault();
    }

    /// <summary>
    /// The stored elements of a catalog or the documents of a document kind that match a
    /// condition, in the order of the catalog or of the document kind; a page of them when an
    /// offset or a limit is given: the rows from the offset, at most the limit. Without a limit
    /// every row is answered, so a last page is one with fewer rows than its limit. The reader
    /// says nothing of how many rows there are in all. Nothing is left out by default: a marked
    /// element or document is answered like any other.
    /// </summary>
    /// <typeparam name="T">Element class of the catalog or document class of the document kind.</typeparam>
    /// <param name="condition">The condition of the elements or of the documents, over the stored standard attributes and the requisites.</param>
    /// <param name="offset">How many rows are left out before the first one answered.</param>
    /// <param name="limit">How many rows are answered at most; null answers every row.</param>
    /// <param name="cancellationToken">Cancels the reading.</param>
    /// <exception cref="InvalidOperationException">
    /// The class is neither an element class of a catalog nor a document class of a document kind of the store,
    /// or the store keeps tenants and the session has no transaction.
    /// </exception>
    /// <exception cref="ArgumentOutOfRangeException">The offset or the limit is negative.</exception>
    public Task<IReadOnlyList<T>> SelectAsync<T>(
        Expression<Func<T, bool>>? condition = null,
        int offset = 0,
        int? limit = null,
        CancellationToken cancellationToken = default)
        where T : class =>
        QueryAsync<T>(_store.Sql.Select(condition, offset, limit), cancellationToken);

    /// <summary>
    /// A query over the elements of a catalog or over the documents of a document kind:
    /// conditions, an order and a page, composed call by call, and answered by its last call.
    /// A query stands beside the readers and filters nothing by default. In a store that keeps
    /// tenants the query reads in a transaction alone, as a reader does.
    /// </summary>
    /// <typeparam name="T">Element class of the catalog or document class of the document kind.</typeparam>
    /// <exception cref="InvalidOperationException">The class is neither an element class of a catalog nor a document class of a document kind of this store.</exception>
    public InfobaseQuery<T> Query<T>()
        where T : class =>
        new(this, _store.Sql, _store.Model.ObjectType(typeof(T)), QueryParts.None);

    /// <summary>
    /// What refers to an element of a catalog or to a document of a document kind: every field
    /// of a register, of a catalog and of a document kind which is a reference to it, with how
    /// many records, elements or documents hold its id in that field; for a document, also the
    /// recorder of the records of every register which declares its document kind. One row per
    /// field that holds at least one of them, in the order of the names; an empty answer when
    /// nothing refers to it. A delete does not look at what refers to an element or a document,
    /// as a deletion in the code of 1C:Enterprise does not: the application asks this reader
    /// first and decides. The reader works whether the store checks references or not. In a
    /// store that keeps tenants these are the rows of the tenant of the transaction.
    /// </summary>
    /// <typeparam name="T">Element class of the catalog or document class of the document kind.</typeparam>
    /// <param name="id">The id of the element or of the document. The empty reference is referred to by nothing.</param>
    /// <param name="cancellationToken">Cancels the reading.</param>
    /// <exception cref="InvalidOperationException">
    /// The class is neither an element class of a catalog nor a document class of a document kind of the store,
    /// or the store keeps tenants and the session has no transaction.
    /// </exception>
    public Task<IReadOnlyList<ElementUse>> UsedByAsync<T>(Guid id, CancellationToken cancellationToken = default)
        where T : class =>
        QueryAsync<ElementUse>(_store.Sql.UsedBy<T>(id), cancellationToken);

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
