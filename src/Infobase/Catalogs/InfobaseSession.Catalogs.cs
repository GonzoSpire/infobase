using System.Data;
using System.Globalization;
using System.Linq.Expressions;
using System.Numerics;
using Infobase.Catalogs;
using Npgsql;

namespace Infobase;

public sealed partial class InfobaseSession
{
    // The code PostgreSQL answers for a violation of a primary key or of a unique index.
    private const string UniqueViolation = "23505";

    /// <summary>
    /// Inserts an element of a catalog. An element without an id gets one before the statement,
    /// and the version of its row is set on the object after it. In a catalog with
    /// autonumbering an element written without a code gets the next one of its code series,
    /// the prefix of the element and a number in all the remaining digits; the code is set on
    /// the object. An element is never inserted predefined: a predefined element comes from
    /// its declaration, by <see cref="WritePredefinedAsync"/>. The statement itself checks the
    /// parent and the owner of the element, so nothing is written when the parent is missing,
    /// is no group where only a group can stand above, is of another owner, is the element
    /// itself or below it, or when the owner is missing. In a store that checks references a
    /// requisite which is a reference is checked the same way: nothing is written while it names
    /// no stored element of its catalog.
    /// </summary>
    /// <typeparam name="T">Element class of the catalog.</typeparam>
    /// <param name="element">The element to insert. Its standard attributes the catalog does not store are left out.</param>
    /// <param name="cancellationToken">Cancels the insert.</param>
    /// <exception cref="InvalidOperationException">
    /// Nothing is written: the catalog has a code and the code of an element is empty or too
    /// long, the description is too long, an owned catalog has an element without an owner, the
    /// id is already stored, the code is not unique, the parent or the owner cannot stand
    /// above the element, or a requisite which is a reference names no stored element. The
    /// prefix of the code leaves no digit or no number is left under it.
    /// The element is to be numbered in a transaction of another isolation level than ReadCommitted.
    /// </exception>
    public async Task InsertAsync<T>(T element, CancellationToken cancellationToken = default)
        where T : CatalogElement
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var catalog = _store.Model.GetCatalog(typeof(T));
        Prepare(catalog, element, inserting: true);

        // The transaction is the session's or the caller's: an error of the database aborts it.
        var inTransaction = Transaction is not null;
        await RunInTransactionAsync(async token =>
        {
            try
            {
                await NumberAsync(catalog, [element], token);

                // The statement answers the version of the new row: no row means that a check failed.
                if (await ExecuteScalarAsync(_store.Sql.Insert(catalog, element), token) is not long version)
                {
                    throw await RefusedAsync(catalog, element, inserting: true, token);
                }

                element.Version = version;
            }
            catch (PostgresException exception) when (exception.SqlState == UniqueViolation)
            {
                throw NotUnique(catalog, element, exception, inTransaction);
            }
        }, cancellationToken);
    }

    /// <summary>
    /// Inserts a set of elements in one statement, as a whole: when one element is refused,
    /// nothing is written, and the transaction of the caller stays usable. Every element
    /// without an id gets one before the statement, and the version of its row is set on the
    /// object after it. In a catalog with autonumbering every element written without a code
    /// gets the next one of its code series, in the order of the set: the prefix of each and a
    /// number in all the remaining digits. The statement checks the parent and the owner of
    /// every element, as an insert of one element does, and that no id and no code of the set
    /// is stored already. The elements of a set do not refer to one another: the parent of an
    /// element of the set is stored before the set is written, and so is an element a requisite
    /// of the set refers to, in a store that checks references.
    /// </summary>
    /// <typeparam name="T">Element class of the catalog.</typeparam>
    /// <param name="elements">
    /// The elements to insert, with the standard attributes the catalog does not store left
    /// out. An empty set writes nothing and does not touch the database.
    /// </param>
    /// <param name="cancellationToken">Cancels the insert.</param>
    /// <exception cref="CatalogWriteException">
    /// Nothing is written: an element cannot be written, as <see cref="InsertAsync{T}"/> refuses
    /// one; two elements of the set share an id or a code; the parent of an element is in the
    /// set; no number is left for an element under its prefix; or the statement refused an
    /// element, by a check of the parent, of the owner or of a reference, or by an id or a code
    /// that is stored already. The exception names every element refused with its reason.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// The set has an element to be numbered and the transaction of the session is of another
    /// isolation level than ReadCommitted. Or another session stored the id or the code of an
    /// element of the set while the set was being written; inside a transaction the sentence
    /// says that the transaction is aborted.
    /// </exception>
    public async Task InsertManyAsync<T>(IEnumerable<T> elements, CancellationToken cancellationToken = default)
        where T : CatalogElement
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(elements);
        var catalog = _store.Model.GetCatalog(typeof(T));
        var set = elements.ToList();
        if (set.Count == 0)
        {
            return;
        }

        Prepare(catalog, set, inserting: true);

        // The transaction is the session's or the caller's: an error of the database aborts it.
        var inTransaction = Transaction is not null;
        await RunInTransactionAsync(async token =>
        {
            Dictionary<Guid, long> written;
            try
            {
                await NumberAsync(catalog, set, token);
                written = await ReadVersionsAsync(_store.Sql.InsertMany(catalog, set), token);
            }
            catch (PostgresException exception) when (exception.SqlState == UniqueViolation)
            {
                // The statement found no stored id or code of the set: another session stored one while the set was being written.
                throw NotUniqueOfSet(catalog, exception, inTransaction);
            }

            if (written.Count != set.Count)
            {
                // The statement writes a set as a whole or not at all: nothing is written, and the database is asked which elements are refused.
                throw await RefusedSetAsync(catalog, set, inserting: true, token);
            }

            foreach (var element in set)
            {
                element.Version = written[element.Id];
            }
        }, cancellationToken);
    }

    /// <summary>
    /// Updates a stored element of a catalog: its code, its description, its parent, its owner
    /// and its requisites. Its kind and its deletion mark stay, and a predefined element stays
    /// predefined. The element carries the version it was read with, and nothing is written when
    /// the stored element is of another version: it was changed by another session, and the
    /// element is to be read again. The version of the written row is set on the object after
    /// it. The statement itself checks the parent and the owner as an insert does, and, in a
    /// store that checks references, that every requisite which is a reference names a stored element.
    /// </summary>
    /// <typeparam name="T">Element class of the catalog.</typeparam>
    /// <param name="element">The element as it is to be stored, as it was read. Its standard attributes the catalog does not store are left out.</param>
    /// <param name="cancellationToken">Cancels the update.</param>
    /// <exception cref="InvalidOperationException">
    /// Nothing is written: the element has no version, as it was not read, the element is not
    /// stored or was changed since it was read, its kind would change, its code is empty or too
    /// long, its description is too long, its owner would change while elements or groups of
    /// another owner are under it, the code is not unique, the parent or the owner cannot
    /// stand above it, or a requisite which is a reference names no stored element.
    /// </exception>
    public async Task UpdateAsync<T>(T element, CancellationToken cancellationToken = default)
        where T : CatalogElement
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var catalog = _store.Model.GetCatalog(typeof(T));
        Prepare(catalog, element, inserting: false);

        // The transaction is the session's or the caller's: an error of the database aborts it.
        var inTransaction = Transaction is not null;
        await RunInTransactionAsync(async token =>
        {
            try
            {
                // The statement answers the version of the written row: no row means that a check failed.
                if (await ExecuteScalarAsync(_store.Sql.Update(catalog, element), token) is not long version)
                {
                    throw await RefusedAsync(catalog, element, inserting: false, token);
                }

                element.Version = version;
            }
            catch (PostgresException exception) when (exception.SqlState == UniqueViolation)
            {
                throw NotUnique(catalog, element, exception, inTransaction);
            }
        }, cancellationToken);
    }

    /// <summary>
    /// Updates a set of stored elements in one statement, as a whole: when one element is
    /// refused, nothing is written, and the transaction of the caller stays usable. Every
    /// element is written as <see cref="UpdateAsync{T}"/> writes one, and the version of its
    /// written row is set on the object after it. The statement checks every element as an
    /// update of one element does, and the parent of each against the tree as the set would
    /// leave it: two moves that pass alone can make a cycle together. The elements of a set do
    /// not refer to one another: the parent of an element of the set is stored before the set
    /// is written, and a reference of an element of the set names no element of the set, in a
    /// store that checks references.
    /// </summary>
    /// <typeparam name="T">Element class of the catalog.</typeparam>
    /// <param name="elements">The elements as they are to be stored, as they were read. An empty set writes nothing and does not touch the database.</param>
    /// <param name="cancellationToken">Cancels the update.</param>
    /// <exception cref="CatalogWriteException">
    /// Nothing is written: an element has no id or no version, as it was not read; two elements
    /// of the set share an id or a code; the parent of an element is in the set; or the
    /// statement refused an element, as <see cref="UpdateAsync{T}"/> refuses one. The exception
    /// names every element refused with its reason.
    /// </exception>
    /// <exception cref="NotSupportedException">The catalog stores nothing an update could change.</exception>
    /// <exception cref="InvalidOperationException">
    /// Another session stored the code of an element of the set while the set was being
    /// written. Inside a transaction the sentence says that the transaction is aborted.
    /// </exception>
    public async Task UpdateManyAsync<T>(IEnumerable<T> elements, CancellationToken cancellationToken = default)
        where T : CatalogElement
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(elements);
        var catalog = _store.Model.GetCatalog(typeof(T));
        var set = elements.ToList();
        if (set.Count == 0)
        {
            return;
        }

        Prepare(catalog, set, inserting: false);

        // The transaction is the session's or the caller's: an error of the database aborts it.
        var inTransaction = Transaction is not null;
        await RunInTransactionAsync(async token =>
        {
            Dictionary<Guid, long> written;
            try
            {
                written = await ReadVersionsAsync(_store.Sql.UpdateMany(catalog, set), token);
            }
            catch (PostgresException exception) when (exception.SqlState == UniqueViolation)
            {
                // The statement found no stored code of the set: another session stored one while the set was being written.
                throw NotUniqueOfSet(catalog, exception, inTransaction);
            }

            if (written.Count != set.Count)
            {
                // The statement writes a set as a whole or not at all: nothing is written, and the database is asked which elements are refused.
                throw await RefusedSetAsync(catalog, set, inserting: false, token);
            }

            foreach (var element in set)
            {
                element.Version = written[element.Id];
            }
        }, cancellationToken);
    }

    /// <summary>
    /// Deletes an element with nothing under it: in a hierarchy, an element with elements or
    /// groups under it is not deleted, as in 1C:Enterprise. The elements of the catalogs the
    /// catalog owns go with it, and of those they own. A predefined element is never deleted,
    /// and neither is an element that owns one in the catalogs it owns. What refers to the
    /// element elsewhere is not looked at, as a deletion in the code of 1C:Enterprise does not:
    /// <see cref="UsedByAsync{T}(Guid, CancellationToken)"/> answers what refers to an element,
    /// and the application decides whether to delete it. A version other than zero makes the
    /// delete refuse the element when the stored one is of another version, as an update does.
    /// </summary>
    /// <typeparam name="T">Element class of the catalog.</typeparam>
    /// <param name="id">Id of the element.</param>
    /// <param name="version">The version of the element as it was read, or zero not to check it.</param>
    /// <param name="cancellationToken">Cancels the delete.</param>
    /// <exception cref="InvalidOperationException">
    /// Nothing is deleted: the element is not stored or is of another version, it is predefined,
    /// it owns a predefined element, or it has elements or groups under it.
    /// </exception>
    public async Task DeleteAsync<T>(Guid id, long version = 0, CancellationToken cancellationToken = default)
        where T : CatalogElement
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var catalog = _store.Model.GetCatalog(typeof(T));

        await RunInTransactionAsync(async token =>
        {
            if (await ExecuteRowsAsync(_store.Sql.Delete(catalog, id, version), token) == 0)
            {
                var flags = await ReadFlagsAsync(_store.Sql.RowRefusals(catalog, id, version), token);
                throw GoneOrChanged(catalog, id, flags)
                    ?? DeleteRefusal(catalog, id, flags)
                    ?? new InvalidOperationException(HasChildren(catalog, id));
            }

            foreach (var statement in _store.Sql.DeleteOwned(catalog, id))
            {
                await ExecuteAsync(statement, token);
            }
        }, cancellationToken);
    }

    /// <summary>
    /// Deletes a set of elements with nothing under them in one statement, as a whole: when
    /// one element is refused, nothing is deleted, and the transaction of the caller stays
    /// usable. In a hierarchy, an element with elements or groups under it refuses the set, as
    /// in 1C:Enterprise; so does a predefined element, and an element that owns one in the
    /// catalogs it owns. The elements of the catalogs the catalog owns go with every deleted
    /// element, and of those they own. A version other than zero makes the delete refuse the
    /// element when the stored one is of another version, as an update does.
    /// </summary>
    /// <typeparam name="T">Element class of the catalog.</typeparam>
    /// <param name="rows">
    /// The elements to delete, each by its id and by the version it was read with, or by zero
    /// not to check it. An empty set deletes nothing and does not touch the database.
    /// </param>
    /// <param name="cancellationToken">Cancels the delete.</param>
    /// <exception cref="CatalogWriteException">
    /// Nothing is deleted: two rows of the set share an id, or an element is not stored, is of
    /// another version than the one given, is predefined, owns a predefined element, or has
    /// elements or groups under it. The exception names every element refused with its reason.
    /// </exception>
    public async Task DeleteManyAsync<T>(IEnumerable<(Guid Id, long Version)> rows, CancellationToken cancellationToken = default)
        where T : CatalogElement
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(rows);
        var catalog = _store.Model.GetCatalog(typeof(T));
        var set = rows.ToList();
        if (set.Count == 0)
        {
            return;
        }

        Prepare(catalog, set);

        await RunInTransactionAsync(async token =>
        {
            if ((await ReadIdsAsync(_store.Sql.DeleteMany(catalog, set), token)).Count != set.Count)
            {
                // The statement deletes a set as a whole or not at all: nothing is deleted, and the database is asked which elements are refused.
                throw await RowsRefusedAsync(catalog, set, token);
            }

            // Every element went, so the chain of the owned catalogs stands on the ids of the set.
            foreach (var statement in _store.Sql.DeleteOwned(catalog, set.Select(row => row.Id).ToArray()))
            {
                await ExecuteAsync(statement, token);
            }
        }, cancellationToken);
    }

    /// <summary>
    /// Marks an element of a catalog for deletion, or clears the mark: everything under it in a
    /// hierarchy gets the same mark, and so do the elements of the catalogs owned by the element
    /// and by everything under it, and of those they own, as in 1C:Enterprise. A marked element
    /// is read like any other. A predefined element is never marked, and neither is an element
    /// whose mark would reach one: itself, a predefined element under it, or one among the
    /// elements of the catalogs it owns. A version other than zero makes the mark refuse the
    /// element when the stored one is of another version, as an update does.
    /// </summary>
    /// <typeparam name="T">Element class of the catalog.</typeparam>
    /// <param name="id">Id of the element.</param>
    /// <param name="mark">True sets the mark, false clears it.</param>
    /// <param name="version">The version of the element as it was read, or zero not to check it.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <exception cref="InvalidOperationException">
    /// Nothing is changed: the element is not stored or is of another version, it is predefined,
    /// or a predefined element is under it or among the elements of the catalogs it owns.
    /// </exception>
    public async Task SetDeletionMarkAsync<T>(Guid id, bool mark = true, long version = 0, CancellationToken cancellationToken = default)
        where T : CatalogElement
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var catalog = _store.Model.GetCatalog(typeof(T));

        await RunInTransactionAsync(async token =>
        {
            var statements = _store.Sql.SetDeletionMark(catalog, id, mark, version);
            if (await ExecuteRowsAsync(statements[0], token) == 0)
            {
                var flags = await ReadFlagsAsync(_store.Sql.RowRefusals(catalog, id, version), token);
                throw GoneOrChanged(catalog, id, flags)
                    ?? MarkRefusal(catalog, id, flags)
                    ?? new InvalidOperationException($"The element '{id}' was not changed in the catalog '{catalog.Name}'.");
            }

            foreach (var statement in statements.Skip(1))
            {
                await ExecuteAsync(statement, token);
            }
        }, cancellationToken);
    }

    /// <summary>
    /// Moves an element of a hierarchical catalog under another parent, or to the root, and
    /// everything under it moves with it: the element alone is written, by its id, and what is
    /// under it keeps its parent and the version of its row, as in 1C:Enterprise. Nothing else of
    /// the element is read or written: not its code, its description, its owner or its
    /// requisites. A version other than zero makes the move refuse the element when the stored
    /// one is of another version, as an update does. The statement itself checks the parent, so
    /// nothing is written when the parent is missing, is no group where only a group can stand
    /// above, has another owner in an owned catalog, or is the element itself or below it.
    /// </summary>
    /// <typeparam name="T">Element class of the catalog.</typeparam>
    /// <param name="id">Id of the element.</param>
    /// <param name="parent">The new parent of the element; null moves it to the root.</param>
    /// <param name="version">The version of the element as it was read, or zero not to check it.</param>
    /// <param name="cancellationToken">Cancels the move.</param>
    /// <exception cref="InvalidOperationException">
    /// The catalog is not hierarchical. Nothing is written: the element is not stored or is of
    /// another version than the one given, the parent cannot stand above it, or the code of the
    /// element is not unique among the elements of the new parent in a catalog whose codes are
    /// unique within the parent; inside a transaction the sentence says that the transaction is
    /// aborted.
    /// </exception>
    public async Task MoveAsync<T>(Guid id, Guid? parent, long version = 0, CancellationToken cancellationToken = default)
        where T : CatalogElement
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var catalog = _store.Model.GetCatalog(typeof(T));

        // The statement is built before the transaction opens, so that a flat catalog is refused before the database is touched.
        var statement = _store.Sql.Move(catalog, id, parent, version);

        // The transaction is the session's or the caller's: an error of the database aborts it.
        var inTransaction = Transaction is not null;
        await RunInTransactionAsync(async token =>
        {
            try
            {
                if (await ExecuteRowsAsync(statement, token) == 0)
                {
                    var flags = await ReadFlagsAsync(_store.Sql.MoveRefusals(catalog, id, parent, version), token);
                    throw MoveRefusal(catalog, id, parent, flags);
                }
            }
            catch (PostgresException exception) when (exception.SqlState == UniqueViolation)
            {
                throw NotUniqueOfMove(catalog, id, parent, exception, inTransaction);
            }
        }, cancellationToken);
    }

    /// <summary>
    /// Writes the predefined elements that are absent, in every catalog of the store that
    /// declares some: each as its element class declares it, under the name of its declaration,
    /// and with a new id when the declaration gives none. A predefined element that is stored
    /// is left as it is: a declaration changes nothing of it. A catalog is written before the
    /// catalogs it owns, whose predefined elements have predefined owners, and a predefined
    /// parent before the elements under it. In a catalog with autonumbering an element declared
    /// without a code gets the next one of its code series. In a store that keeps tenants these
    /// are the elements of the tenant of the transaction: the application writes them when it
    /// creates a tenant, and <c>EnsureCreatedAsync</c> writes none. Nothing happens, and the
    /// database is not touched, when no catalog declares predefined elements.
    /// </summary>
    /// <param name="cancellationToken">Cancels the writing.</param>
    /// <exception cref="CatalogWriteException">
    /// Nothing is written to a catalog: one of its predefined elements is refused, as an element
    /// of a set is by <see cref="InsertManyAsync{T}"/>, and the exception names every element
    /// refused with its reason. What the catalogs before it wrote stays written in the
    /// transaction of the caller.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// An element is to be numbered and the transaction of the session is of another isolation
    /// level than ReadCommitted. Or another session stored an id or a code of an element while
    /// it was being written; inside a transaction the sentence says that the transaction is
    /// aborted.
    /// </exception>
    public async Task WritePredefinedAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_store.Model.Catalogs.All(catalog => !catalog.HasPredefined))
        {
            return;
        }

        await RunInTransactionAsync(async token =>
        {
            // What this write stored, by catalog: an owned catalog finds there the ids of the predefined elements of its owner.
            var stored = new Dictionary<CatalogDefinition, Dictionary<string, Guid>>();
            foreach (var catalog in _store.Model.Catalogs.OrderBy(OwnersAbove))
            {
                if (catalog.HasPredefined)
                {
                    await WritePredefinedOfAsync(catalog, stored, token);
                }
            }
        }, cancellationToken);

        // A catalog comes after its owner, and its owner after its own.
        static int OwnersAbove(CatalogDefinition catalog)
        {
            var count = 0;
            for (var above = catalog.Owner; above is not null; above = above.Owner)
            {
                count++;
            }

            return count;
        }
    }

    // Writes the predefined elements of one catalog that are absent, once the catalogs it owns are written.
    private async Task WritePredefinedOfAsync(
        CatalogDefinition catalog,
        Dictionary<CatalogDefinition, Dictionary<string, Guid>> stored,
        CancellationToken cancellationToken)
    {
        // Two sessions that write the same elements wait for one another: the second reads what the first stored, and finds nothing to write.
        await ExecuteAsync(_store.Sql.LockPredefined(catalog), cancellationToken);
        var names = await ReadPredefinedAsync(_store.Sql.StoredPredefined(catalog), cancellationToken);
        stored.Add(catalog, names);

        var inTransaction = Transaction is not null;
        var ofOwner = catalog.Owner is { } owner && stored.TryGetValue(owner, out var declared) ? declared : new Dictionary<string, Guid>();
        foreach (var level in Absent(catalog, names, ofOwner))
        {
            var elements = level.Select(entry => entry.Element).ToList();
            Prepare(catalog, elements, inserting: true);
            foreach (var (name, element) in level)
            {
                // Prepare leaves the name out of every insert, as the application never gives one: here the library does.
                element.Predefined = name;
            }

            try
            {
                await NumberAsync(catalog, elements, cancellationToken);

                // The statement writes a level as a whole or not at all: nothing is written, and the database is asked which elements are refused.
                if ((await ReadVersionsAsync(_store.Sql.InsertMany(catalog, elements), cancellationToken)).Count != elements.Count)
                {
                    throw await RefusedSetAsync(catalog, elements, inserting: true, cancellationToken);
                }
            }
            catch (PostgresException exception) when (exception.SqlState == UniqueViolation)
            {
                throw NotUniqueOfSet(catalog, exception, inTransaction);
            }

            // What this write stored is stored for the levels after and for the catalogs this one owns, which find their owners in it.
            foreach (var (name, element) in level)
            {
                names[name] = element.Id;
            }
        }
    }

    /// <summary>The element of a catalog with the id, or null when there is none.</summary>
    public async Task<T?> GetAsync<T>(Guid id, CancellationToken cancellationToken = default)
        where T : CatalogElement
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return (await QueryAsync<T>(_store.Sql.Get<T>(id), cancellationToken)).FirstOrDefault();
    }

    /// <summary>
    /// The predefined element of a catalog with the name, or null when it is not stored: the
    /// elements of a store that keeps no tenants are written by <c>EnsureCreatedAsync</c>, and
    /// those of a tenant by <see cref="WritePredefinedAsync"/>. The name is the name of the
    /// property that declares the element in the element class. A predefined element is read
    /// like any other, and this reader answers the same element <c>GetAsync</c> answers by its
    /// id.
    /// </summary>
    /// <typeparam name="T">Element class of the catalog.</typeparam>
    /// <param name="name">The name of the predefined element: the name of the static property that declares it.</param>
    /// <param name="cancellationToken">Cancels the reading.</param>
    /// <exception cref="InvalidOperationException">The catalog declares no predefined element of the name.</exception>
    public async Task<T?> GetPredefinedAsync<T>(string name, CancellationToken cancellationToken = default)
        where T : CatalogElement
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return (await QueryAsync<T>(_store.Sql.GetPredefined<T>(name), cancellationToken)).FirstOrDefault();
    }

    /// <summary>
    /// The first element of a catalog with the code, in the order of the catalog, or null when
    /// there is none. The series of the catalog says what tells an element from another with the
    /// same code.
    /// </summary>
    /// <param name="code">The code of the element.</param>
    /// <param name="owner">The owner of the element: the series WithinOwner needs it.</param>
    /// <param name="parent">The parent of the element: null is the root in the series WithinParent.</param>
    /// <param name="cancellationToken">Cancels the reading.</param>
    /// <exception cref="InvalidOperationException">The catalog has no code, or the series needs a scope that is not given.</exception>
    public async Task<T?> FindByCodeAsync<T>(string code, Guid? owner = null, Guid? parent = null, CancellationToken cancellationToken = default)
        where T : CatalogElement
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return (await QueryAsync<T>(_store.Sql.FindByCode<T>(code, owner, parent), cancellationToken)).FirstOrDefault();
    }

    /// <summary>
    /// The first element of a catalog with the description, in the order of the catalog, or null
    /// when there is none: a description is not checked for uniqueness.
    /// </summary>
    /// <exception cref="InvalidOperationException">The catalog has no description.</exception>
    public async Task<T?> FindByDescriptionAsync<T>(string description, CancellationToken cancellationToken = default)
        where T : CatalogElement
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return (await QueryAsync<T>(_store.Sql.FindByDescription<T>(description), cancellationToken)).FirstOrDefault();
    }

    /// <summary>
    /// The stored elements of a catalog that match a condition, in the order of the catalog; a
    /// page of them when an offset or a limit is given: the rows from the offset, at most the
    /// limit. Without a limit every row is answered, so a last page is one with fewer rows than
    /// its limit. The reader says nothing of how many rows there are in all.
    /// </summary>
    /// <param name="condition">The condition of the elements.</param>
    /// <param name="offset">How many rows are left out before the first one answered.</param>
    /// <param name="limit">How many rows are answered at most; null answers every row.</param>
    /// <param name="cancellationToken">Cancels the reading.</param>
    /// <exception cref="ArgumentOutOfRangeException">The offset or the limit is negative.</exception>
    public Task<IReadOnlyList<T>> SelectAsync<T>(
        Expression<Func<T, bool>>? condition = null,
        int offset = 0,
        int? limit = null,
        CancellationToken cancellationToken = default)
        where T : CatalogElement =>
        QueryAsync<T>(_store.Sql.Select(condition, offset, limit), cancellationToken);

    /// <summary>
    /// The elements and groups directly under a parent, in the order of the catalog; without a
    /// parent, those of the root. Only those that match a condition, when there is one. A page
    /// of them when an offset or a limit is given: the rows from the offset, at most the limit.
    /// The reader says nothing of how many rows there are in all.
    /// </summary>
    /// <param name="parent">The parent of the elements and groups; null for the root.</param>
    /// <param name="condition">The condition of the elements and groups.</param>
    /// <param name="offset">How many rows are left out before the first one answered.</param>
    /// <param name="limit">How many rows are answered at most; null answers every row.</param>
    /// <param name="cancellationToken">Cancels the reading.</param>
    /// <exception cref="InvalidOperationException">The catalog is not hierarchical.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The offset or the limit is negative.</exception>
    public Task<IReadOnlyList<T>> SelectByParentAsync<T>(
        Guid? parent = null,
        Expression<Func<T, bool>>? condition = null,
        int offset = 0,
        int? limit = null,
        CancellationToken cancellationToken = default)
        where T : CatalogElement =>
        QueryAsync<T>(_store.Sql.SelectByParent<T>(parent, condition, offset, limit), cancellationToken);

    /// <summary>
    /// The elements and groups of one owner, in the order of the catalog. Only those that match
    /// a condition, when there is one. A page of them when an offset or a limit is given: the
    /// rows from the offset, at most the limit. The reader says nothing of how many rows there
    /// are in all.
    /// </summary>
    /// <param name="owner">The owner of the elements and groups.</param>
    /// <param name="condition">The condition of the elements and groups.</param>
    /// <param name="offset">How many rows are left out before the first one answered.</param>
    /// <param name="limit">How many rows are answered at most; null answers every row.</param>
    /// <param name="cancellationToken">Cancels the reading.</param>
    /// <exception cref="InvalidOperationException">The catalog has no owner.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The offset or the limit is negative.</exception>
    public Task<IReadOnlyList<T>> SelectByOwnerAsync<T>(
        Guid owner,
        Expression<Func<T, bool>>? condition = null,
        int offset = 0,
        int? limit = null,
        CancellationToken cancellationToken = default)
        where T : CatalogElement =>
        QueryAsync<T>(_store.Sql.SelectByOwner<T>(owner, condition, offset, limit), cancellationToken);

    /// <summary>
    /// Every element and group under a parent, on every level, without the parent itself; in the
    /// order of the catalog, in depth first, so that a parent comes before its children. Without
    /// a parent, everything in the catalog, and the elements of the root come first. A condition
    /// selects the rows that are answered; the traversal goes through the whole tree, so an
    /// element is answered under a parent that does not match it. A page is cut from the rows
    /// answered, in the order of the tree, so a child can come without the parent that precedes
    /// it; the traversal goes through the whole tree all the same. The reader says nothing of how
    /// many rows there are in all.
    /// </summary>
    /// <param name="parent">The parent of the elements and groups; null for the root.</param>
    /// <param name="condition">The condition of the elements and groups.</param>
    /// <param name="offset">How many rows are left out before the first one answered.</param>
    /// <param name="limit">How many rows are answered at most; null answers every row.</param>
    /// <param name="cancellationToken">Cancels the reading.</param>
    /// <exception cref="InvalidOperationException">The catalog is not hierarchical.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The offset or the limit is negative.</exception>
    public Task<IReadOnlyList<T>> SelectInHierarchyAsync<T>(
        Guid? parent = null,
        Expression<Func<T, bool>>? condition = null,
        int offset = 0,
        int? limit = null,
        CancellationToken cancellationToken = default)
        where T : CatalogElement =>
        QueryAsync<T>(_store.Sql.SelectInHierarchy<T>(parent, condition, offset, limit), cancellationToken);

    /// <summary>
    /// A query over the elements of a catalog: conditions, an order and a page, composed call by
    /// call, and answered by its last call. A query stands beside the readers and filters nothing
    /// by default: the children of a parent are a condition of it, <c>Where(x => x.Parent == parent)</c>,
    /// and a tree is read by <c>SelectInHierarchyAsync</c>. In a store that keeps tenants the
    /// query reads in a transaction alone, as a reader does.
    /// </summary>
    /// <typeparam name="T">Element class of the catalog.</typeparam>
    /// <exception cref="InvalidOperationException">The element class is not a catalog of this store.</exception>
    public InfobaseQuery<T> Query<T>() where T : CatalogElement =>
        new(this, _store.Sql, _store.Model.GetCatalog<T>(), QueryParts.None);

    /// <summary>
    /// What refers to an element of the catalog: every field of a register and of a catalog
    /// which is a reference to it, with how many records or elements hold its id in that field.
    /// One row per field that holds at least one of them, in the order of the names; an empty
    /// answer when nothing refers to the element. A delete does not look at what refers to an
    /// element, as a deletion in the code of 1C:Enterprise does not: the application asks this
    /// reader first and decides. The reader works whether the store checks references or not.
    /// In a store that keeps tenants these are the rows of the tenant of the transaction.
    /// </summary>
    /// <typeparam name="T">Element class of the catalog.</typeparam>
    /// <param name="id">The id of the element. The empty reference is referred to by nothing.</param>
    /// <param name="cancellationToken">Cancels the reading.</param>
    public Task<IReadOnlyList<ElementUse>> UsedByAsync<T>(Guid id, CancellationToken cancellationToken = default)
        where T : CatalogElement =>
        QueryAsync<ElementUse>(_store.Sql.UsedBy<T>(id), cancellationToken);

    /// <summary>
    /// Checks that an element can be written, before the database is touched, and fills what a
    /// write fills: the id of a new element, and nothing of what the catalog does not store. A
    /// standard attribute the catalog does not store is left out, as the period of a record of a
    /// register without periodicity. In a catalog with autonumbering an element left without a
    /// code stays without one: the write gives it the next of its code series. An insert leaves
    /// the name of a predefined element out: only a write of the predefined elements gives it.
    /// </summary>
    /// <exception cref="InvalidOperationException">The element cannot be written. Nothing reaches the database.</exception>
    internal static void Prepare<T>(CatalogDefinition catalog, T element, bool inserting)
        where T : CatalogElement
    {
        if (inserting)
        {
            // The id is set before the statement, so that the application can refer to the element right away.
            if (element.Id == Guid.Empty)
            {
                element.Id = Guid.NewGuid();
            }

            // The mark is set by SetDeletionMarkAsync alone, and the name of a predefined element by WritePredefinedAsync alone.
            element.DeletionMark = false;
            element.Predefined = null;
        }
        else if (element.Id == Guid.Empty)
        {
            throw new InvalidOperationException(
                $"The element of the catalog '{catalog.Name}' has no id: an update writes a stored element. Set its Id, or insert it.");
        }
        else if (element.Version == 0)
        {
            throw new InvalidOperationException(
                $"The element '{element.Id}' of the catalog '{catalog.Name}' has no version: an update writes an element as it was read. "
                + "Read it first, change it, then write it.");
        }

        if (!catalog.HasGroups)
        {
            element.IsGroup = false;
        }

        if (!catalog.HasCode)
        {
            element.Code = null;
        }
        else if (string.IsNullOrEmpty(element.Code) && (element.IsGroup || (catalog.HasAutonumbering && inserting)))
        {
            // A group may have no code, and in a catalog with autonumbering the write gives the next one to an element left without: the code is left out here in both.
            element.Code = null;
        }
        else if (string.IsNullOrEmpty(element.Code))
        {
            throw new InvalidOperationException(
                $"The catalog '{catalog.Name}' has a code, and the code of the element '{element.Id}' is empty: "
                + "every element of a catalog with a code has one.");
        }
        else if (element.Code.Length > catalog.CodeLength)
        {
            throw new InvalidOperationException(
                $"The code '{element.Code}' of the element '{element.Id}' has {element.Code.Length} characters; "
                + $"the code of the catalog '{catalog.Name}' has at most {catalog.CodeLength}.");
        }

        if (!catalog.HasAutonumbering)
        {
            element.CodePrefix = null;
        }
        else if (inserting && element.Code is null)
        {
            // The write numbers the element after its prefix: at least one digit of the code is left for the number.
            element.CodePrefix = string.IsNullOrEmpty(element.CodePrefix) ? null : element.CodePrefix;
            if (element.CodePrefix is { } prefix && prefix.Length >= catalog.CodeLength)
            {
                throw new InvalidOperationException(
                    $"The prefix '{prefix}' of the code of the element '{element.Id}' leaves no digit in the code of the catalog '{catalog.Name}', "
                    + $"which has at most {catalog.CodeLength} characters.");
            }
        }

        if (!catalog.HasDescription)
        {
            element.Description = null;
        }
        else if (element.Description is { } description && description.Length > catalog.DescriptionLength)
        {
            throw new InvalidOperationException(
                $"The description of the element '{element.Id}' has {description.Length} characters; "
                + $"the description of the catalog '{catalog.Name}' has at most {catalog.DescriptionLength}.");
        }

        if (!catalog.IsHierarchical)
        {
            element.Parent = null;
        }
        else if (element.Parent == element.Id)
        {
            throw new InvalidOperationException($"The element '{element.Id}' cannot be its own parent in the catalog '{catalog.Name}'.");
        }

        if (!catalog.IsOwned)
        {
            element.Owner = null;
        }
        else if (element.Owner is null)
        {
            throw new InvalidOperationException(
                $"The catalog '{catalog.Name}' is owned, and every element of it has an owner: the element '{element.Id}' has none.");
        }

        if (!catalog.HasPredefined)
        {
            // The column stands on every table, and the statements of a catalog name it from its first declaration on.
            element.Predefined = null;
        }
    }

    /// <summary>
    /// A fresh element as a declaration gives it: the standard attributes and the requisites of
    /// the declared element, and neither its version nor its marks. A declaration is kept by
    /// the model, and it is never written itself.
    /// </summary>
    internal static CatalogElement CopyOf(CatalogDefinition catalog, CatalogElement declared)
    {
        var element = (CatalogElement)Activator.CreateInstance(catalog.ElementType)!;
        element.Id = declared.Id;
        element.Code = declared.Code;
        element.CodePrefix = declared.CodePrefix;
        element.Description = declared.Description;
        element.Parent = declared.Parent;
        element.IsGroup = declared.IsGroup;
        element.Owner = declared.Owner;
        foreach (var field in catalog.Requisites)
        {
            field.Property.SetValue(element, field.Property.GetValue(declared));
        }

        return element;
    }

    /// <summary>
    /// The predefined elements a write of a catalog has to write: its declarations that are
    /// absent, by level. Every element is a fresh copy of its declaration, with a new id when
    /// the declaration gives none and with the name of the declaration; a parent or an owner
    /// given by a name is the id of the predefined element of that name, stored or written in a
    /// level before. An element whose parent is a predefined element that is absent comes one
    /// level under it, as a parent is stored before what goes under it; everything else is of
    /// the first level.
    /// </summary>
    /// <param name="catalog">The catalog whose predefined elements are to be written.</param>
    /// <param name="stored">
    /// The predefined elements of the catalog that are stored, their id by their name.
    /// </param>
    /// <param name="storedOfOwner">
    /// The predefined elements of the owner of the catalog that are stored, their id by their
    /// name; an empty one when the catalog has no owner or its owner declares none.
    /// </param>
    /// <exception cref="InvalidOperationException">
    /// An owner given by a name is not stored: the predefined elements of the owner are to be written first.
    /// </exception>
    internal static IReadOnlyList<IReadOnlyList<(string Name, CatalogElement Element)>> Absent(
        CatalogDefinition catalog,
        IReadOnlyDictionary<string, Guid> stored,
        IReadOnlyDictionary<string, Guid> storedOfOwner)
    {
        var pending = catalog.Predefined.Where(declared => !stored.ContainsKey(declared.Name)).ToList();
        var written = new Dictionary<string, Guid>(StringComparer.Ordinal);
        var levels = new List<IReadOnlyList<(string Name, CatalogElement Element)>>();
        while (pending.Count > 0)
        {
            // What is ready against the levels written before, and not against what this level writes as it goes: a parent never goes in the level of what is under it.
            var ready = pending.Where(declared => declared.Parent is not { } above || stored.ContainsKey(above) || written.ContainsKey(above)).ToList();
            if (ready.Count == 0)
            {
                // The build of the store refuses parents in a circle, so every element left has a parent written before it.
                throw new InvalidOperationException(
                    $"The predefined elements of the catalog '{catalog.Name}' are parents of one another in a circle.");
            }

            var level = new List<(string Name, CatalogElement Element)>();
            foreach (var declared in ready)
            {
                var element = CopyOf(catalog, declared.Element);
                if (element.Id == Guid.Empty)
                {
                    // Every tenant writes its own elements, and the declaration gives one id: the id comes from the write when it gives none.
                    element.Id = Guid.NewGuid();
                }

                if (declared.Parent is { } parent)
                {
                    element.Parent = stored.TryGetValue(parent, out var storedParent) ? storedParent : written[parent];
                }

                if (declared.Owner is { } owner)
                {
                    // The owner is a predefined element of the owner of the catalog, which is written before the catalogs it owns.
                    if (!storedOfOwner.TryGetValue(owner, out var storedOwner))
                    {
                        throw new InvalidOperationException(
                            $"The predefined element '{declared.Name}' of the catalog '{catalog.Name}' has the owner '{owner}', which is not stored: "
                            + $"write the predefined elements of the catalog '{catalog.Owner!.Name}' first.");
                    }

                    element.Owner = storedOwner;
                }

                level.Add((declared.Name, element));
                written[declared.Name] = element.Id;
            }

            levels.Add(level);
            pending = pending.Except(ready).ToList();
        }

        return levels;
    }

    /// <summary>
    /// Checks that a set of elements can be written, before the database is touched: every
    /// element as <see cref="Prepare{T}(CatalogDefinition, T, bool)"/> checks one, with the
    /// refusals collected rather than the first one thrown; then the set as a whole, whose
    /// elements have distinct ids and distinct codes in the code series, and none of which is
    /// the parent of another.
    /// </summary>
    /// <exception cref="CatalogWriteException">The set cannot be written. Nothing reaches the database.</exception>
    internal static void Prepare<T>(CatalogDefinition catalog, IReadOnlyList<T> elements, bool inserting)
        where T : CatalogElement
    {
        // The refusals by the place of the element in the set: an element that fails more than one check is named once for each.
        var refused = new List<RefusedElement>?[elements.Count];
        var prepared = new List<(int Position, T Element)>();
        for (var index = 0; index < elements.Count; index++)
        {
            var element = elements[index] ?? throw new InvalidOperationException($"The set has a null element at position {index + 1}.");
            try
            {
                Prepare(catalog, element, inserting);
                prepared.Add((index, element));
            }
            catch (InvalidOperationException error)
            {
                Refuse(index, error.Message, element);
            }
        }

        // One id, one element: the statement tells the rows of a set apart by the id.
        foreach (var group in prepared.GroupBy(entry => entry.Element.Id).Where(group => group.Count() > 1))
        {
            foreach (var (position, element) in group)
            {
                Refuse(position, SameId(catalog, element.Id), element);
            }
        }

        if (catalog.HasCode && catalog.CodeSeries != CodeSeries.None)
        {
            // The codes are unique as the index of the series makes them: by its key, and a group without a code is no key.
            var coded = prepared.Where(entry => entry.Element.Code is not null);
            foreach (var group in coded.GroupBy(entry => CodeKey(catalog, entry.Element)).Where(group => group.Count() > 1))
            {
                foreach (var (position, element) in group)
                {
                    Refuse(position, SameCode(catalog, element), element);
                }
            }
        }

        if (catalog.IsHierarchical)
        {
            // A set refers to nothing of its own: the parent of an element of it is stored before the set is written.
            var ids = prepared.Select(entry => entry.Element.Id).ToHashSet();
            foreach (var (position, element) in prepared.Where(entry => entry.Element.Parent is { } parent && ids.Contains(parent)))
            {
                Refuse(position, ParentInSet(catalog, element), element);
            }
        }

        var reasons = refused.OfType<List<RefusedElement>>().SelectMany(entry => entry).ToList();
        if (reasons.Count > 0)
        {
            throw new CatalogWriteException(catalog.Name, elements.Count, reasons);
        }

        void Refuse(int position, string reason, T element) => (refused[position] ??= []).Add(new RefusedElement(element.Id, reason, element));
    }

    /// <summary>Checks that a set of rows can be deleted, before the database is touched: one id, one row.</summary>
    /// <exception cref="CatalogWriteException">Two rows of the set share an id. Nothing reaches the database.</exception>
    internal static void Prepare(CatalogDefinition catalog, IReadOnlyList<(Guid Id, long Version)> rows)
    {
        var counts = rows.GroupBy(row => row.Id).ToDictionary(group => group.Key, group => group.Count());
        var refused = rows
            .Where(row => counts[row.Id] > 1)
            .Select(row => new RefusedElement(row.Id, SameId(catalog, row.Id), null))
            .ToList();
        if (refused.Count > 0)
        {
            throw new CatalogWriteException(catalog.Name, rows.Count, refused);
        }
    }

    /// <summary>
    /// Gives a code to every element written without one, inside the transaction of the write:
    /// locks the code series of each, reads the greatest code stored under the prefix of each,
    /// and numbers the elements after it, in the order of the set. The greatest code is read
    /// in a statement of its own, after the lock, so that it is what the transaction before it
    /// committed: two writes never take one number.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// The transaction of the session is of another isolation level than ReadCommitted, or an
    /// element written alone cannot be numbered.
    /// </exception>
    /// <exception cref="CatalogWriteException">An element of a set cannot be numbered.</exception>
    private async Task NumberAsync<T>(CatalogDefinition catalog, IReadOnlyList<T> elements, CancellationToken cancellationToken)
        where T : CatalogElement
    {
        if (!catalog.HasAutonumbering || elements.All(element => element.Code is not null))
        {
            return;
        }

        // Under another isolation level the greatest code would be read as of the start of the transaction, not as it stands after the wait for the lock.
        RequireReadCommitted(catalog);
        await ExecuteAsync(_store.Sql.LockSeries(catalog, SeriesToLock(catalog, elements)), cancellationToken);
        var targets = elements
            .Where(element => element.Code is null)
            .Select(element => KeyOf(catalog, element))
            .Distinct()
            .ToList();
        var greatest = await ReadGreatestAsync(_store.Sql.GreatestCodes(catalog, targets), catalog, cancellationToken);

        // A code of another form stands above the numbered ones of its prefix: the series where the greatest is of another form are read again, for the numbered form alone.
        var other = targets.Where(target => greatest.TryGetValue(target, out var code) && code is not null && NumberOf(catalog, target.Prefix, code) is null).ToList();
        if (other.Count > 0)
        {
            foreach (var (series, exact) in await ReadGreatestAsync(_store.Sql.GreatestExactCodes(catalog, other), catalog, cancellationToken))
            {
                greatest[series] = exact;
            }
        }

        Number(catalog, elements, greatest);
    }

    /// <summary>
    /// Gives a code to the elements written without one, in the order of the set: the prefix of
    /// each and one more than the greatest number among the codes read from the database and
    /// the codes the set holds in the same code series that are of the form under the same
    /// prefix, given by hand or given by the library to an element before. A prefix that is
    /// another followed by digits alone has its room inside the room of that other one, so the
    /// two are numbered past one another. A number that does not fit the digits the code has
    /// left after the prefix refuses the element: an element written alone with an
    /// <see cref="InvalidOperationException"/>, a set with a <see cref="CatalogWriteException"/>.
    /// </summary>
    internal static void Number<T>(
        CatalogDefinition catalog,
        IReadOnlyList<T> elements,
        IReadOnlyDictionary<(Guid? Series, string Prefix), string?> greatest)
        where T : CatalogElement
    {
        // The codes the set holds, by series: those given by hand, then those the library gives as it goes.
        var held = new Dictionary<Guid, List<string>>();
        foreach (var element in elements.Where(element => element.Code is not null))
        {
            Hold(held, catalog, element, element.Code!);
        }

        var unnumbered = elements.Where(element => element.Code is null).ToList();
        var keys = unnumbered.Select(element => KeyOf(catalog, element)).Distinct().ToList();

        // The next number free under a series and a prefix the set has numbered in before.
        var next = new Dictionary<(Guid? Series, string Prefix), BigInteger>();
        var refused = new List<RefusedElement>();
        foreach (var element in unnumbered)
        {
            var key = KeyOf(catalog, element);
            BigInteger number;
            if (next.TryGetValue(key, out var free))
            {
                number = free;
            }
            else
            {
                var stored = (greatest.TryGetValue(key, out var code) ? NumberOf(catalog, key.Prefix, code) : null) ?? BigInteger.Zero;
                var hand = held.TryGetValue(key.Series ?? Guid.Empty, out var codes) ? codes.Select(code => NumberOf(catalog, key.Prefix, code) ?? BigInteger.Zero).Max() : BigInteger.Zero;
                number = (stored > hand ? stored : hand) + 1;
            }

            var digits = catalog.CodeLength - key.Prefix.Length;
            if (number >= BigInteger.Pow(10, digits))
            {
                refused.Add(new RefusedElement(element.Id, Exhausted(catalog, element, digits), element));
                continue;
            }

            element.Code = key.Prefix + number.ToString(CultureInfo.InvariantCulture).PadLeft(digits, '0');
            Hold(held, catalog, element, element.Code);

            // A prefix that is another followed by digits alone has its room inside the room of that other one, and a code given under either is of the form under both: the numbering under the other goes past it. A prefix the set has not numbered in yet reads the code among those the set holds when it comes to it.
            foreach (var other in keys)
            {
                if (other != key && other.Series == key.Series && next.TryGetValue(other, out var candidate) && NumberOf(catalog, other.Prefix, element.Code) is { } under && candidate <= under)
                {
                    next[other] = under + 1;
                }
            }

            next[key] = number + 1;
        }

        if (refused.Count > 0)
        {
            if (elements.Count == 1)
            {
                throw new InvalidOperationException(refused[0].Reason);
            }

            throw new CatalogWriteException(catalog.Name, elements.Count, refused);
        }
    }

    // The series and the prefix an element without a code is numbered under: the empty prefix when it has none.
    private static (Guid? Series, string Prefix) KeyOf(CatalogDefinition catalog, CatalogElement element) =>
        (SeriesOf(catalog, element), element.CodePrefix ?? string.Empty);

    // Puts a code among those a set holds in the series of the element. The root is Guid.Empty, which no stored element has for its id.
    private static void Hold(Dictionary<Guid, List<string>> held, CatalogDefinition catalog, CatalogElement element, string code)
    {
        var series = SeriesOf(catalog, element) ?? Guid.Empty;
        if (!held.TryGetValue(series, out var codes))
        {
            held[series] = codes = [];
        }

        codes.Add(code);
    }

    // The number of a code of the form the library gives, the prefix and digits in all the remaining digits of the code; null for a code of any other form.
    private static BigInteger? NumberOf(CatalogDefinition catalog, string prefix, string? code)
    {
        if (code is null || code.Length != catalog.CodeLength || !code.StartsWith(prefix, StringComparison.Ordinal))
        {
            return null;
        }

        var number = code[prefix.Length..];
        return number.All(char.IsAsciiDigit) ? BigInteger.Parse(number, CultureInfo.InvariantCulture) : null;
    }

    // The code series an element is numbered in: its owner, its parent with null for the root, or nothing where the whole catalog is one series.
    private static Guid? SeriesOf(CatalogDefinition catalog, CatalogElement element) => catalog.CodeSeries switch
    {
        CodeSeries.WithinOwner => element.Owner,
        CodeSeries.WithinParent => element.Parent,
        _ => null,
    };

    // The series to lock, each once and in ascending order with the root first: every session takes them in this order, so that two sets never wait for each other.
    private static Guid?[] SeriesToLock<T>(CatalogDefinition catalog, IReadOnlyList<T> elements)
        where T : CatalogElement =>
        elements.Where(element => element.Code is null).Select(element => SeriesOf(catalog, element)).Distinct().OrderBy(series => series).ToArray()!;

    private static string Exhausted(CatalogDefinition catalog, CatalogElement element, int digits) =>
        $"The element '{element.Id}' cannot be numbered {Scope(catalog, element)}: every number of {digits} {(digits == 1 ? "digit" : "digits")}"
        + (element.CodePrefix is { } prefix ? $" after the prefix '{prefix}'" : string.Empty) + " is taken.";

    /// <summary>
    /// Reads the greatest code stored under each series and prefix, as <c>Sql.GreatestCodes</c>
    /// answers it: the code by the series and the prefix, null when none is stored.
    /// </summary>
    private async Task<Dictionary<(Guid? Series, string Prefix), string?>> ReadGreatestAsync(
        SqlStatement statement,
        CatalogDefinition catalog,
        CancellationToken cancellationToken)
    {
        await using var command = statement.ToCommand(Connection, Transaction);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var greatest = new Dictionary<(Guid? Series, string Prefix), string?>();
        while (await reader.ReadAsync(cancellationToken))
        {
            // The whole catalog has no series column, and the root of a hierarchy answers NULL for its parent.
            var column = 0;
            Guid? series = null;
            if (catalog.CodeSeries != CodeSeries.WholeCatalog)
            {
                series = reader.IsDBNull(0) ? null : reader.GetGuid(0);
                column = 1;
            }

            greatest[(series, reader.GetString(column))] = reader.IsDBNull(column + 1) ? null : reader.GetString(column + 1);
        }

        return greatest;
    }

    // An element is numbered after the greatest code stored, which is read after a wait for the lock of its series: under another isolation level the read would not see what was committed during the wait, and the code would not be unique.
    private void RequireReadCommitted(CatalogDefinition catalog)
    {
        if (Transaction is { IsolationLevel: not (IsolationLevel.ReadCommitted or IsolationLevel.ReadUncommitted) })
        {
            throw new InvalidOperationException(
                $"The catalog '{catalog.Name}' has autonumbering, which reads the greatest code stored before it writes: "
                + "number its elements in a transaction of the isolation level ReadCommitted.");
        }
    }

    private static string SameId(CatalogDefinition catalog, Guid id) =>
        $"The set has more than one element with the id '{id}' in the catalog '{catalog.Name}': one id, one element.";

    private static string SameCode(CatalogDefinition catalog, CatalogElement element) =>
        $"The set has more than one element with the code '{element.Code}' {Scope(catalog, element)}: one code, one element.";

    private static string ParentInSet(CatalogDefinition catalog, CatalogElement element) =>
        $"The parent '{element.Parent}' of the element '{element.Id}' is written in the same set: "
        + "write it first, then what goes under it.";

    // The key a code is unique by, as the index of the code series is built: the code, and what the series puts in front of it.
    private static string CodeKey(CatalogDefinition catalog, CatalogElement element) => catalog.CodeSeries switch
    {
        CodeSeries.WithinOwner => $"{element.Owner}\u001f{element.Code}",
        CodeSeries.WithinParent => $"{element.Parent}\u001f{element.Code}",
        _ => element.Code!,
    };

    /// <summary>
    /// The failure that made an insert or an update answer no row. The statement carries its
    /// checks and tells nothing more, so the database is asked which one failed.
    /// </summary>
    private async Task<Exception> RefusedAsync(
        CatalogDefinition catalog,
        CatalogElement element,
        bool inserting,
        CancellationToken cancellationToken)
    {
        var flags = await ReadFlagsAsync(_store.Sql.Refusals(catalog, element), cancellationToken);
        // The statement answered no row, and when every check passes now it was refused for what the database no longer shows.
        return new InvalidOperationException(Refusal(catalog, element, inserting, flags) ?? NotWritten(catalog, element.Id));
    }

    /// <summary>
    /// The first check an element fails, as the sentence that names it; null when every check
    /// passes. The flags are those of <c>Sql.Refusals</c>, for one element or for one row of a
    /// set, whose statement also tells whether the id and the code are stored already.
    /// </summary>
    private string? Refusal(CatalogDefinition catalog, CatalogElement element, bool inserting, Dictionary<string, object> flags)
    {
        var stored = Flag(flags, "stored");
        if (!inserting && !stored)
        {
            return NotStored(catalog, element.Id);
        }

        if (!inserting && !Flag(flags, "unchanged"))
        {
            return Changed(catalog, element.Id);
        }

        if (stored && Flag(flags, "stored_is_group") != element.IsGroup)
        {
            return $"The element '{element.Id}' is stored as {(element.IsGroup ? "an element" : "a group")} of the catalog '{catalog.Name}' "
                + $"and cannot become {(element.IsGroup ? "a group" : "an element")}: the kind of a stored element cannot change.";
        }

        if (StandsAbove(catalog, element.Id, element.Parent, flags) is { } stands)
        {
            return stands;
        }

        if (flags.ContainsKey("owner_exists") && !Flag(flags, "owner_exists"))
        {
            return $"The owner '{element.Owner}' of the element '{element.Id}' is not an element of the catalog '{catalog.Owner!.Name}'.";
        }

        if (ParentOfAnotherOwner(catalog, element.Id, element.Parent, flags) is { } anotherOwner)
        {
            return anotherOwner;
        }

        if (Flag(flags, "children_of_another_owner"))
        {
            return $"The owner of the element '{element.Id}' of the catalog '{catalog.Name}' cannot change: elements or groups under it "
                + "have another owner. Move what is under it out of it first.";
        }

        if (RequisiteNotStored(catalog, element, flags) is { } notStored)
        {
            return notStored;
        }

        // Only the statement of a set looks for these: one element alone reaches the primary key and the index of the code series.
        if (Flag(flags, "id_taken"))
        {
            return $"The element '{element.Id}' is already stored in the catalog '{catalog.Name}': insert a new element, or update the stored one.";
        }

        if (Flag(flags, "code_taken"))
        {
            return $"The code '{element.Code}' of the element '{element.Id}' is not unique {Scope(catalog, element)}.";
        }

        return null;
    }

    // The first requisite of an element which is a reference and names no stored element, as the sentence that names it. Null when everyone does, and when the store checks no references: its statements carry no flag of a reference.
    private string? RequisiteNotStored(CatalogDefinition catalog, CatalogElement element, Dictionary<string, object> flags)
    {
        foreach (var field in catalog.Requisites.Where(field => field.Reference is not null))
        {
            var column = field.ColumnName + "_exists";
            if (flags.ContainsKey(column) && !Flag(flags, column))
            {
                return $"The requisite '{field.PropertyName}' of the element '{element.Id}' names the element "
                    + $"'{ReferenceType.IdOf(field.Property.GetValue(element))}' of the catalog '{_store.Model.GetCatalog(field.Reference!).Name}', "
                    + "which is not stored.";
            }
        }

        return null;
    }

    // The reasons of a set that its statement did not write: the database is asked, for every element, which check failed.
    private async Task<Exception> RefusedSetAsync<T>(
        CatalogDefinition catalog,
        IReadOnlyList<T> set,
        bool inserting,
        CancellationToken cancellationToken)
        where T : CatalogElement
    {
        var flags = await ReadFlagsOfRowsAsync(_store.Sql.Refusals(catalog, set, inserting), cancellationToken);
        var refused = new List<RefusedElement>();
        foreach (var element in set)
        {
            // Only an element that fails a check is refused; the others are not written because a set is written as a whole.
            if (flags.TryGetValue(element.Id, out var ofRow) && Refusal(catalog, element, inserting, ofRow) is { } reason)
            {
                refused.Add(new RefusedElement(element.Id, reason, element));
            }
        }

        // The statement wrote nothing, and no check fails now: the set was refused for what the database no longer shows.
        return refused.Count > 0
            ? new CatalogWriteException(catalog.Name, set.Count, refused)
            : new InvalidOperationException($"The set was not written to the catalog '{catalog.Name}'.");
    }

    // The first check that fails among those by which a parent stands above an element: it is stored, it is a group where only a group can stand, and it is not the element itself or below it. Null when every one passes or none applies.
    private static string? StandsAbove(CatalogDefinition catalog, Guid id, Guid? parent, Dictionary<string, object> flags)
    {
        if (flags.ContainsKey("parent_exists") && !Flag(flags, "parent_exists"))
        {
            return $"The parent '{parent}' of the element '{id}' is not an element of the catalog '{catalog.Name}'.";
        }

        if (flags.ContainsKey("parent_is_group") && !Flag(flags, "parent_is_group"))
        {
            return $"The parent '{parent}' of the element '{id}' is not a group of the catalog '{catalog.Name}': "
                + "only a group can be a parent there.";
        }

        return Flag(flags, "cycle")
            ? $"The parent '{parent}' of the element '{id}' is the element itself or below it in the catalog "
                + $"'{catalog.Name}': an element cannot be its own ancestor."
            : null;
    }

    // Whether the parent of an element has another owner, which an owned catalog refuses: null when it has the owner of the element.
    private static string? ParentOfAnotherOwner(CatalogDefinition catalog, Guid id, Guid? parent, Dictionary<string, object> flags) =>
        flags.ContainsKey("parent_owner") && !Flag(flags, "parent_owner")
            ? $"The parent '{parent}' of the element '{id}' has another owner in the catalog '{catalog.Name}': "
                + "an element and its parent have one owner."
            : null;

    // The failure that made a move answer no row: the element is gone, was changed since it was read, or the parent cannot stand above it.
    private static InvalidOperationException MoveRefusal(CatalogDefinition catalog, Guid id, Guid? parent, Dictionary<string, object> flags)
    {
        if (GoneOrChanged(catalog, id, flags) is { } gone)
        {
            return gone;
        }

        // The statement wrote no row, and when every check passes now it was refused for what the database no longer shows.
        return new InvalidOperationException(
            StandsAbove(catalog, id, parent, flags)
            ?? ParentOfAnotherOwner(catalog, id, parent, flags)
            ?? $"The element '{id}' was not moved in the catalog '{catalog.Name}'.");
    }

    // The reasons of a set of rows that the delete did not delete.
    private async Task<Exception> RowsRefusedAsync(
        CatalogDefinition catalog,
        IReadOnlyList<(Guid Id, long Version)> rows,
        CancellationToken cancellationToken)
    {
        var flags = await ReadFlagsOfRowsAsync(_store.Sql.RowRefusals(catalog, rows), cancellationToken);
        var refused = new List<RefusedElement>();
        foreach (var row in rows)
        {
            if (flags.TryGetValue(row.Id, out var ofRow) && RowRefusal(catalog, row.Id, ofRow) is { } reason)
            {
                refused.Add(new RefusedElement(row.Id, reason, null));
            }
        }

        return refused.Count > 0
            ? new CatalogWriteException(catalog.Name, rows.Count, refused)
            : new InvalidOperationException($"The set was not deleted from the catalog '{catalog.Name}'.");
    }

    // The first check a row of a delete fails: the element is gone, was changed since it was read, is predefined, owns a predefined element, or has children.
    private static string? RowRefusal(CatalogDefinition catalog, Guid id, Dictionary<string, object> flags) =>
        !Flag(flags, "stored") ? NotStored(catalog, id)
        : !Flag(flags, "unchanged") ? Changed(catalog, id)
        : PredefinedName(flags) is { } name ? Deleted(catalog, id, name)
        : Flag(flags, "owns_predefined") ? OwnsPredefined(catalog, id)
        : Flag(flags, "has_children") ? HasChildren(catalog, id)
        : null;

    // The first check a delete by id fails among those of a predefined element, or null: the element is one, or owns one in the catalogs it owns.
    private static InvalidOperationException? DeleteRefusal(CatalogDefinition catalog, Guid id, Dictionary<string, object> flags) =>
        PredefinedName(flags) is { } name ? new InvalidOperationException(Deleted(catalog, id, name))
        : Flag(flags, "owns_predefined") ? new InvalidOperationException(OwnsPredefined(catalog, id))
        : null;

    // The first check a mark by id fails among those of a predefined element, or null: the element is one, or its mark would reach one. In a flat catalog what it reaches is what it owns, which "owns_predefined" says.
    private static InvalidOperationException? MarkRefusal(CatalogDefinition catalog, Guid id, Dictionary<string, object> flags) =>
        PredefinedName(flags) is { } name ? new InvalidOperationException(Marked(catalog, id, name))
        : Flag(flags, "reaches_predefined") || Flag(flags, "owns_predefined") ? new InvalidOperationException(ReachesPredefined(catalog, id))
        : null;

    // The name of the predefined element the flags say a row is, or null: the flags of a catalog that declares none carry no such column, and a row that is not predefined reads NULL.
    private static string? PredefinedName(Dictionary<string, object> flags) =>
        flags.TryGetValue("predefined", out var value) ? value as string : null;

    // The failure that made a delete or a mark by id answer no row: the element is gone, or is not of the version given.
    private static InvalidOperationException? GoneOrChanged(CatalogDefinition catalog, Guid id, Dictionary<string, object> flags) =>
        !Flag(flags, "stored") ? new InvalidOperationException(NotStored(catalog, id))
        : flags.ContainsKey("unchanged") && !Flag(flags, "unchanged") ? new InvalidOperationException(Changed(catalog, id))
        : null;

    private static string NotStored(CatalogDefinition catalog, Guid id) =>
        $"The element '{id}' is not stored in the catalog '{catalog.Name}'.";

    private static string Changed(CatalogDefinition catalog, Guid id) =>
        $"The element '{id}' of the catalog '{catalog.Name}' was changed by another session since it was read: "
        + "read it again and repeat the change.";

    private static string NotWritten(CatalogDefinition catalog, Guid id) =>
        $"The element '{id}' was not written to the catalog '{catalog.Name}'.";

    private static string HasChildren(CatalogDefinition catalog, Guid id) =>
        $"The element '{id}' of the catalog '{catalog.Name}' has elements or groups under it and cannot be deleted: "
        + "delete what is under it first.";

    private static string Deleted(CatalogDefinition catalog, Guid id, string name) =>
        $"The element '{id}' of the catalog '{catalog.Name}' is the predefined element '{name}' and cannot be deleted.";

    private static string Marked(CatalogDefinition catalog, Guid id, string name) =>
        $"The element '{id}' of the catalog '{catalog.Name}' is the predefined element '{name}' and cannot be marked for deletion.";

    private static string OwnsPredefined(CatalogDefinition catalog, Guid id) =>
        $"The element '{id}' of the catalog '{catalog.Name}' owns a predefined element, in the catalogs it owns, and cannot be deleted.";

    private static string ReachesPredefined(CatalogDefinition catalog, Guid id) =>
        $"The element '{id}' of the catalog '{catalog.Name}' has a predefined element under it, or in the catalogs it owns, "
        + "and cannot be marked for deletion.";

    /// <summary>
    /// A violation of the primary key or of the index of the code series of a catalog, as a
    /// sentence: the statements alone answer the exception of PostgreSQL. In the transaction of
    /// the session or of the caller the violation aborted the transaction, and the sentence says so.
    /// </summary>
    private static InvalidOperationException NotUnique(CatalogDefinition catalog, CatalogElement element, PostgresException exception, bool inTransaction)
    {
        var message = exception.ConstraintName switch
        {
            var constraint when constraint == "pk_" + catalog.Name =>
                $"The element '{element.Id}' is already stored in the catalog '{catalog.Name}': insert a new element, or update the stored one.",
            var constraint when constraint == "ux_" + catalog.Name + "_code" =>
                $"The code '{element.Code}' of the element '{element.Id}' is not unique {Scope(catalog, element)}.",
            _ => $"The element '{element.Id}' of the catalog '{catalog.Name}' is refused by the constraint '{exception.ConstraintName}' of its table.",
        };

        // An error of the database aborts the transaction: only a rollback can follow, and the sentence says so.
        if (inTransaction)
        {
            message += " The transaction is aborted: roll it back.";
        }

        return new InvalidOperationException(message, exception);
    }

    /// <summary>
    /// A violation of uniqueness that the statement of a set could not see, as a sentence: the
    /// statement found no stored id and no stored code among the rows of the set, so another
    /// session stored one while the set was being written. The statement wrote nothing.
    /// </summary>
    private static InvalidOperationException NotUniqueOfSet(CatalogDefinition catalog, PostgresException exception, bool inTransaction)
    {
        var message = exception.ConstraintName switch
        {
            var constraint when constraint == "pk_" + catalog.Name =>
                $"Another session stored an element with the id of an element of the set in the catalog '{catalog.Name}' "
                + "while the set was being written. The statement wrote nothing.",
            var constraint when constraint == "ux_" + catalog.Name + "_code" =>
                $"Another session stored an element with the code of an element of the set in the catalog '{catalog.Name}' "
                + "while the set was being written. The statement wrote nothing.",
            _ => $"The set was refused by the constraint '{exception.ConstraintName}' of the table of the catalog '{catalog.Name}'.",
        };

        // An error of the database aborts the transaction: only a rollback can follow, and the sentence says so.
        if (inTransaction)
        {
            message += " The transaction is aborted: roll it back.";
        }

        return new InvalidOperationException(message, exception);
    }

    /// <summary>
    /// A violation of the index of the code series by a move, as a sentence: the codes of the
    /// catalog are unique within the parent, and the code of the element is taken under the new
    /// one. The code is not read, as the statement writes the parent alone. In the transaction
    /// of the session or of the caller the violation aborted the transaction, and the sentence says so.
    /// </summary>
    private static InvalidOperationException NotUniqueOfMove(CatalogDefinition catalog, Guid id, Guid? parent, PostgresException exception, bool inTransaction)
    {
        var message = exception.ConstraintName == "ux_" + catalog.Name + "_code"
            ? $"The code of the element '{id}' of the catalog '{catalog.Name}' is not unique {WithinParent(catalog, parent)}."
            : $"The element '{id}' of the catalog '{catalog.Name}' was not moved: it is refused by the constraint '{exception.ConstraintName}' of its table.";

        // An error of the database aborts a transaction: only a rollback can follow, and the sentence says so.
        if (inTransaction)
        {
            message += " The transaction is aborted: roll it back.";
        }

        return new InvalidOperationException(message, exception);
    }

    // Where the codes of a catalog are unique, for the message of a code that is not.
    private static string Scope(CatalogDefinition catalog, CatalogElement element) => catalog.CodeSeries switch
    {
        CodeSeries.WithinOwner => $"among the elements of the owner '{element.Owner}' in the catalog '{catalog.Name}'",
        CodeSeries.WithinParent => WithinParent(catalog, element.Parent),
        _ => $"in the catalog '{catalog.Name}'",
    };

    // Where the codes of the series WithinParent are unique: under the parent of the element, or at the root.
    private static string WithinParent(CatalogDefinition catalog, Guid? parent) => parent is { } above
        ? $"among the elements of the parent '{above}' in the catalog '{catalog.Name}'"
        : $"among the elements of the root of the catalog '{catalog.Name}'";

    private static bool Flag(Dictionary<string, object> flags, string column) =>
        flags.TryGetValue(column, out var value) && value is true;

    /// <summary>Runs a statement and answers how many rows it wrote.</summary>
    private async Task<int> ExecuteRowsAsync(SqlStatement statement, CancellationToken cancellationToken)
    {
        await using var command = statement.ToCommand(Connection, Transaction);
        return await command.ExecuteNonQueryAsync(cancellationToken);
    }

    /// <summary>
    /// Runs a statement that answers one count, the count of a query, and reads it. In a store
    /// that keeps tenants the session has to have a transaction, as for any reading.
    /// </summary>
    internal async Task<long> CountAsync(SqlStatement statement, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        RequireTransaction();
        return (long)(await ExecuteScalarAsync(statement, cancellationToken))!;
    }

    /// <summary>Runs a statement and answers the first column of its first row, or null when there is none.</summary>
    private async Task<object?> ExecuteScalarAsync(SqlStatement statement, CancellationToken cancellationToken)
    {
        await using var command = statement.ToCommand(Connection, Transaction);
        return await command.ExecuteScalarAsync(cancellationToken);
    }

    /// <summary>Reads the one row of a statement of flags, by the name of its columns.</summary>
    private async Task<Dictionary<string, object>> ReadFlagsAsync(SqlStatement statement, CancellationToken cancellationToken)
    {
        await using var command = statement.ToCommand(Connection, Transaction);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        await reader.ReadAsync(cancellationToken);
        return Enumerable.Range(0, reader.FieldCount).ToDictionary(reader.GetName, reader.GetValue);
    }

    /// <summary>
    /// Reads a statement of flags with one row per element, the id of the element first: the
    /// flags of a row, by the name of their columns, answered by the id of its element.
    /// </summary>
    private async Task<Dictionary<Guid, Dictionary<string, object>>> ReadFlagsOfRowsAsync(SqlStatement statement, CancellationToken cancellationToken)
    {
        await using var command = statement.ToCommand(Connection, Transaction);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var flags = new Dictionary<Guid, Dictionary<string, object>>();
        while (await reader.ReadAsync(cancellationToken))
        {
            flags.Add(reader.GetGuid(0), Enumerable.Range(1, reader.FieldCount - 1).ToDictionary(reader.GetName, reader.GetValue));
        }

        return flags;
    }

    /// <summary>Reads a statement that answers the id and the version of every row of a set it wrote: the versions by the id.</summary>
    private async Task<Dictionary<Guid, long>> ReadVersionsAsync(SqlStatement statement, CancellationToken cancellationToken)
    {
        await using var command = statement.ToCommand(Connection, Transaction);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var versions = new Dictionary<Guid, long>();
        while (await reader.ReadAsync(cancellationToken))
        {
            versions.Add(reader.GetGuid(0), reader.GetInt64(1));
        }

        return versions;
    }

    /// <summary>Reads a statement that answers ids in its first column: every row of a set it wrote, or every reference that is not stored.</summary>
    private async Task<HashSet<Guid>> ReadIdsAsync(SqlStatement statement, CancellationToken cancellationToken)
    {
        await using var command = statement.ToCommand(Connection, Transaction);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var ids = new HashSet<Guid>();
        while (await reader.ReadAsync(cancellationToken))
        {
            ids.Add(reader.GetGuid(0));
        }

        return ids;
    }

    /// <summary>Reads a statement that answers the name and the id of every predefined element stored: the ids by the names.</summary>
    private async Task<Dictionary<string, Guid>> ReadPredefinedAsync(SqlStatement statement, CancellationToken cancellationToken)
    {
        await using var command = statement.ToCommand(Connection, Transaction);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var stored = new Dictionary<string, Guid>(StringComparer.Ordinal);
        while (await reader.ReadAsync(cancellationToken))
        {
            stored.Add(reader.GetString(0), reader.GetGuid(1));
        }

        return stored;
    }
}
