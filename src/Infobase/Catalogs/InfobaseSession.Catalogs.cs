using System.Linq.Expressions;
using Infobase.Catalogs;
using Npgsql;

namespace Infobase;

public sealed partial class InfobaseSession
{
    // The code PostgreSQL answers for a violation of a primary key or of a unique index.
    private const string UniqueViolation = "23505";

    /// <summary>
    /// Inserts an element of a catalog. An element without an id gets one before the statement,
    /// and it is set on the object. The statement itself checks the parent and the owner of the
    /// element, so nothing is written when the parent is missing, is no group where only a group
    /// can stand above, is the element itself or below it, or when the owner is missing.
    /// </summary>
    /// <typeparam name="T">Element class of the catalog.</typeparam>
    /// <param name="element">The element to insert. Its standard attributes the catalog does not store are left out.</param>
    /// <param name="cancellationToken">Cancels the insert.</param>
    /// <exception cref="InvalidOperationException">
    /// Nothing is written: the catalog has a code and the code of the element is empty or too
    /// long, the description is too long, an owned catalog has an element without an owner, the
    /// id is already stored, the code is not unique, or the parent or the owner cannot stand
    /// above the element.
    /// </exception>
    public async Task InsertAsync<T>(T element, CancellationToken cancellationToken = default)
        where T : CatalogElement
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var catalog = _store.Model.GetCatalog(typeof(T));
        Prepare(catalog, element, inserting: true);

        await RunInTransactionAsync(async token =>
        {
            try
            {
                if (await ExecuteRowsAsync(_store.Sql.Insert(catalog, element), token) == 0)
                {
                    throw await RefusedAsync(catalog, element, inserting: true, token);
                }
            }
            catch (PostgresException exception) when (exception.SqlState == UniqueViolation)
            {
                throw NotUnique(catalog, element, exception);
            }
        }, cancellationToken);
    }

    /// <summary>
    /// Updates a stored element of a catalog: its code, its description, its parent, its owner
    /// and its requisites. Its kind and its deletion mark stay. The statement itself checks the
    /// parent and the owner as an insert does.
    /// </summary>
    /// <typeparam name="T">Element class of the catalog.</typeparam>
    /// <param name="element">The element as it is to be stored. Its standard attributes the catalog does not store are left out.</param>
    /// <param name="cancellationToken">Cancels the update.</param>
    /// <exception cref="InvalidOperationException">
    /// Nothing is written: the element is not stored, its kind would change, its code is empty or
    /// too long, its description is too long, the code is not unique, or the parent or the owner
    /// cannot stand above it.
    /// </exception>
    public async Task UpdateAsync<T>(T element, CancellationToken cancellationToken = default)
        where T : CatalogElement
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var catalog = _store.Model.GetCatalog(typeof(T));
        Prepare(catalog, element, inserting: false);

        await RunInTransactionAsync(async token =>
        {
            try
            {
                if (await ExecuteRowsAsync(_store.Sql.Update(catalog, element), token) == 0)
                {
                    throw await RefusedAsync(catalog, element, inserting: false, token);
                }
            }
            catch (PostgresException exception) when (exception.SqlState == UniqueViolation)
            {
                throw NotUnique(catalog, element, exception);
            }
        }, cancellationToken);
    }

    /// <summary>
    /// Deletes an element with nothing under it: in a hierarchy, an element with elements or
    /// groups under it is not deleted, as in 1C:Enterprise. The elements of the catalogs the
    /// catalog owns go with it, and of those they own. What refers to the element elsewhere, a
    /// dimension of a register or a requisite of another element, is not looked at.
    /// </summary>
    /// <typeparam name="T">Element class of the catalog.</typeparam>
    /// <param name="id">Id of the element.</param>
    /// <param name="cancellationToken">Cancels the delete.</param>
    /// <exception cref="InvalidOperationException">Nothing is deleted: the element is not stored, or it has elements or groups under it.</exception>
    public async Task DeleteAsync<T>(Guid id, CancellationToken cancellationToken = default)
        where T : CatalogElement
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var catalog = _store.Model.GetCatalog(typeof(T));

        await RunInTransactionAsync(async token =>
        {
            if (await ExecuteRowsAsync(_store.Sql.Delete(catalog, id), token) == 0)
            {
                var flags = await ReadFlagsAsync(_store.Sql.DeleteRefusals(catalog, id), token);
                throw Flag(flags, "has_children")
                    ? new InvalidOperationException(
                        $"The element '{id}' of the catalog '{catalog.Name}' has elements or groups under it and cannot be deleted: "
                        + "delete what is under it first.")
                    : NotStored(catalog, id);
            }

            foreach (var statement in _store.Sql.DeleteOwned(catalog, id))
            {
                await ExecuteAsync(statement, token);
            }
        }, cancellationToken);
    }

    /// <summary>
    /// Marks an element of a catalog for deletion, or clears the mark: everything under it in a
    /// hierarchy gets the same mark, and so do the elements of the catalogs owned by the element
    /// and by everything under it, and of those they own, as in 1C:Enterprise. A marked element
    /// is read like any other.
    /// </summary>
    /// <typeparam name="T">Element class of the catalog.</typeparam>
    /// <param name="id">Id of the element.</param>
    /// <param name="mark">True sets the mark, false clears it.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <exception cref="InvalidOperationException">Nothing is changed: the element is not stored.</exception>
    public async Task SetDeletionMarkAsync<T>(Guid id, bool mark = true, CancellationToken cancellationToken = default)
        where T : CatalogElement
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var catalog = _store.Model.GetCatalog(typeof(T));

        await RunInTransactionAsync(async token =>
        {
            var statements = _store.Sql.SetDeletionMark(catalog, id, mark);
            if (await ExecuteRowsAsync(statements[0], token) == 0)
            {
                throw NotStored(catalog, id);
            }

            foreach (var statement in statements.Skip(1))
            {
                await ExecuteAsync(statement, token);
            }
        }, cancellationToken);
    }

    /// <summary>The element of a catalog with the id, or null when there is none.</summary>
    public async Task<T?> GetAsync<T>(Guid id, CancellationToken cancellationToken = default)
        where T : CatalogElement
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return (await QueryAsync<T>(_store.Sql.Get<T>(id), cancellationToken)).FirstOrDefault();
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

    /// <summary>The stored elements of a catalog that match a condition, in the order of the catalog.</summary>
    public Task<IReadOnlyList<T>> SelectAsync<T>(
        Expression<Func<T, bool>>? condition = null,
        CancellationToken cancellationToken = default)
        where T : CatalogElement =>
        QueryAsync<T>(_store.Sql.Select(condition), cancellationToken);

    /// <summary>
    /// The elements and groups directly under a parent, in the order of the catalog; without a
    /// parent, those of the root.
    /// </summary>
    /// <exception cref="InvalidOperationException">The catalog is not hierarchical.</exception>
    public Task<IReadOnlyList<T>> SelectByParentAsync<T>(Guid? parent = null, CancellationToken cancellationToken = default)
        where T : CatalogElement =>
        QueryAsync<T>(_store.Sql.SelectByParent<T>(parent), cancellationToken);

    /// <summary>The elements and groups of one owner, in the order of the catalog.</summary>
    /// <exception cref="InvalidOperationException">The catalog has no owner.</exception>
    public Task<IReadOnlyList<T>> SelectByOwnerAsync<T>(Guid owner, CancellationToken cancellationToken = default)
        where T : CatalogElement =>
        QueryAsync<T>(_store.Sql.SelectByOwner<T>(owner), cancellationToken);

    /// <summary>
    /// Every element and group under a parent, on every level, without the parent itself; in the
    /// order of the catalog, in depth first, so that a parent comes before its children. Without
    /// a parent, everything in the catalog, and the elements of the root come first.
    /// </summary>
    /// <exception cref="InvalidOperationException">The catalog is not hierarchical.</exception>
    public Task<IReadOnlyList<T>> SelectInHierarchyAsync<T>(Guid? parent = null, CancellationToken cancellationToken = default)
        where T : CatalogElement =>
        QueryAsync<T>(_store.Sql.SelectInHierarchy<T>(parent), cancellationToken);

    /// <summary>
    /// Checks that an element can be written, before the database is touched, and fills what a
    /// write fills: the id of a new element, and nothing of what the catalog does not store. A
    /// standard attribute the catalog does not store is left out, as the period of a record of a
    /// register without periodicity.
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

            // The mark is set by SetDeletionMarkAsync alone.
            element.DeletionMark = false;
        }
        else if (element.Id == Guid.Empty)
        {
            throw new InvalidOperationException(
                $"The element of the catalog '{catalog.Name}' has no id: an update writes a stored element. Set its Id, or insert it.");
        }

        if (!catalog.HasCode)
        {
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

        if (!catalog.HasGroups)
        {
            element.IsGroup = false;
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
    }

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
        var stored = Flag(flags, "stored");
        if (!inserting && !stored)
        {
            return NotStored(catalog, element.Id);
        }

        if (stored && Flag(flags, "stored_is_group") != element.IsGroup)
        {
            return new InvalidOperationException(
                $"The element '{element.Id}' is stored as {(element.IsGroup ? "an element" : "a group")} of the catalog '{catalog.Name}' "
                + $"and cannot become {(element.IsGroup ? "a group" : "an element")}: the kind of a stored element cannot change.");
        }

        if (flags.ContainsKey("parent_exists") && !Flag(flags, "parent_exists"))
        {
            return new InvalidOperationException(
                $"The parent '{element.Parent}' of the element '{element.Id}' is not an element of the catalog '{catalog.Name}'.");
        }

        if (flags.ContainsKey("parent_is_group") && !Flag(flags, "parent_is_group"))
        {
            return new InvalidOperationException(
                $"The parent '{element.Parent}' of the element '{element.Id}' is not a group of the catalog '{catalog.Name}': "
                + "only a group can be a parent there.");
        }

        if (Flag(flags, "cycle"))
        {
            return new InvalidOperationException(
                $"The parent '{element.Parent}' of the element '{element.Id}' is the element itself or below it in the catalog "
                + $"'{catalog.Name}': an element cannot be its own ancestor.");
        }

        if (flags.ContainsKey("owner_exists") && !Flag(flags, "owner_exists"))
        {
            return new InvalidOperationException(
                $"The owner '{element.Owner}' of the element '{element.Id}' is not an element of the catalog '{catalog.Owner!.Name}'.");
        }

        return new InvalidOperationException($"The element '{element.Id}' was not written to the catalog '{catalog.Name}'.");
    }

    private static InvalidOperationException NotStored(CatalogDefinition catalog, Guid id) =>
        new($"The element '{id}' is not stored in the catalog '{catalog.Name}'.");

    /// <summary>
    /// A violation of the primary key or of the index of the code series of a catalog, as a
    /// sentence: the statements alone answer the exception of PostgreSQL.
    /// </summary>
    private static InvalidOperationException NotUnique(CatalogDefinition catalog, CatalogElement element, PostgresException exception) =>
        exception.ConstraintName switch
        {
            var constraint when constraint == "pk_" + catalog.Name => new InvalidOperationException(
                $"The element '{element.Id}' is already stored in the catalog '{catalog.Name}': insert a new element, or update the stored one."),
            var constraint when constraint == "ux_" + catalog.Name + "_code" => new InvalidOperationException(
                $"The code '{element.Code}' of the element '{element.Id}' is not unique {Scope(catalog, element)}."),
            _ => new InvalidOperationException(
                $"The element '{element.Id}' of the catalog '{catalog.Name}' is refused by the constraint '{exception.ConstraintName}' of its table."),
        };

    // Where the codes of a catalog are unique, for the message of a code that is not.
    private static string Scope(CatalogDefinition catalog, CatalogElement element) => catalog.CodeSeries switch
    {
        CodeSeries.WithinOwner => $"among the elements of the owner '{element.Owner}' in the catalog '{catalog.Name}'",
        CodeSeries.WithinParent when element.Parent is { } parent => $"among the elements of the parent '{parent}' in the catalog '{catalog.Name}'",
        CodeSeries.WithinParent => $"among the elements of the root of the catalog '{catalog.Name}'",
        _ => $"in the catalog '{catalog.Name}'",
    };

    private static bool Flag(Dictionary<string, object> flags, string column) =>
        flags.TryGetValue(column, out var value) && value is true;

    /// <summary>Runs a statement and answers how many rows it wrote.</summary>
    private async Task<int> ExecuteRowsAsync(SqlStatement statement, CancellationToken cancellationToken)
    {
        await using var command = statement.ToCommand(Connection, Transaction);
        return await command.ExecuteNonQueryAsync(cancellationToken);
    }

    /// <summary>Reads the one row of a statement of flags, by the name of its columns.</summary>
    private async Task<Dictionary<string, object>> ReadFlagsAsync(SqlStatement statement, CancellationToken cancellationToken)
    {
        await using var command = statement.ToCommand(Connection, Transaction);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        await reader.ReadAsync(cancellationToken);
        return Enumerable.Range(0, reader.FieldCount).ToDictionary(reader.GetName, reader.GetValue);
    }
}
