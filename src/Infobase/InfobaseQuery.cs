using System.Linq.Expressions;

namespace Infobase;

/// <summary>The parts of a query over the elements of a catalog or over the documents of a document kind, as <see cref="InfobaseQuery{T}"/> collects them.</summary>
internal sealed record QueryParts(
    IReadOnlyList<LambdaExpression> Conditions,
    IReadOnlyList<(LambdaExpression Key, bool Descending)> Keys,
    int Offset,
    int? Limit,
    bool Paged)
{
    public static QueryParts None { get; } = new([], [], 0, null, false);
}

/// <summary>
/// A query over the elements of a catalog or over the documents of a document kind:
/// conditions, an order and a page, composed call by call. Every call answers the query with
/// the part added and changes nothing of the query it was called on, so that two queries are
/// built from one. A last call builds the statement and answers the rows, in the transaction
/// of the session. Nothing is filtered by default: a marked element or document is answered
/// like any other, and a condition says what is left out.
/// </summary>
/// <typeparam name="T">Element class of the catalog or document class of the document kind.</typeparam>
public sealed class InfobaseQuery<T>
    where T : class
{
    private readonly InfobaseSession _session;
    private readonly InfobaseSqlBuilder _sql;
    private readonly IObjectType _type;
    private readonly QueryParts _parts;

    internal InfobaseQuery(InfobaseSession session, InfobaseSqlBuilder sql, IObjectType type, QueryParts parts)
    {
        _session = session;
        _sql = sql;
        _type = type;
        _parts = parts;
    }

    /// <summary>
    /// The query with a condition its rows have to match, joined by AND with those the query
    /// has already. A null condition adds none, as in a reader.
    /// </summary>
    /// <param name="condition">The condition of the elements or of the documents, over the stored standard attributes and the requisites.</param>
    public InfobaseQuery<T> Where(Expression<Func<T, bool>>? condition) =>
        condition is null ? this : new(_session, _sql, _type, _parts with { Conditions = [.. _parts.Conditions, condition] });

    /// <summary>
    /// The query ordered by a stored field of the element or of the document, from the
    /// smallest: the keys after the first go by <see cref="ThenBy"/>, and the id ends the order.
    /// Without a key the query answers in the order of the catalog or of the document kind.
    /// </summary>
    /// <param name="key">The field the rows are ordered by, <c>x => x.Code</c> or <c>x => x.Date</c>.</param>
    /// <exception cref="InvalidOperationException">The query is ordered already.</exception>
    public InfobaseQuery<T> OrderBy(Expression<Func<T, object?>> key) => Ordered(key, descending: false);

    /// <summary>
    /// The query ordered by a stored field of the element or of the document, from the
    /// greatest: as <see cref="OrderBy"/>, the other way round.
    /// </summary>
    /// <param name="key">The field the rows are ordered by, <c>x => x.Code</c> or <c>x => x.Date</c>.</param>
    /// <exception cref="InvalidOperationException">The query is ordered already.</exception>
    public InfobaseQuery<T> OrderByDescending(Expression<Func<T, object?>> key) => Ordered(key, descending: true);

    /// <summary>
    /// The query with a key after the first: the rows that tie on the keys before are ordered
    /// by it, from the smallest.
    /// </summary>
    /// <param name="key">The field the rows are ordered by, <c>x => x.Description</c> or <c>x => x.Number</c>.</param>
    /// <exception cref="InvalidOperationException">The query has no first key.</exception>
    public InfobaseQuery<T> ThenBy(Expression<Func<T, object?>> key) => Added(key, descending: false);

    /// <summary>The query with a key after the first: as <see cref="ThenBy"/>, the other way round.</summary>
    /// <param name="key">The field the rows are ordered by, <c>x => x.Description</c> or <c>x => x.Number</c>.</param>
    /// <exception cref="InvalidOperationException">The query has no first key.</exception>
    public InfobaseQuery<T> ThenByDescending(Expression<Func<T, object?>> key) => Added(key, descending: true);

    /// <summary>
    /// The query with a page of its rows: <paramref name="offset"/> rows are left out and at
    /// most <paramref name="limit"/> are answered, in the order of the query. Without a limit
    /// every row is answered from the offset, so a last page is one with fewer rows than its
    /// limit. A query is paged once: the page of another place is asked of the query this one
    /// was built from.
    /// </summary>
    /// <param name="offset">How many rows are left out before the first one answered.</param>
    /// <param name="limit">How many rows are answered at most; null answers every row.</param>
    /// <exception cref="ArgumentOutOfRangeException">The offset or the limit is negative.</exception>
    /// <exception cref="InvalidOperationException">The query has a page already.</exception>
    public InfobaseQuery<T> Page(int offset = 0, int? limit = null)
    {
        InfobaseSqlBuilder.CheckPage(offset, limit);
        if (_parts.Paged)
        {
            throw new InvalidOperationException(
                $"The query over the {_type.TypeName} '{_type.Name}' has a page already: every call answers a query of its own, "
                + "so Page is asked of the query this one was built from.");
        }

        return new(_session, _sql, _type, _parts with { Offset = offset, Limit = limit, Paged = true });
    }

    /// <summary>
    /// The statement of the query, to run it another way: its <c>Text</c> and its <c>Parameters</c>.
    /// </summary>
    /// <exception cref="NotSupportedException">A condition or a key of the query cannot be translated.</exception>
    public SqlStatement ToStatement() => _sql.Query(_type, _parts.Conditions, _parts.Keys, _parts.Offset, _parts.Limit);

    /// <summary>
    /// The elements or the documents that match the conditions of the query, in the order of
    /// the query, a page of them when the query has one. Every row answered carries the version
    /// of its row.
    /// </summary>
    /// <param name="cancellationToken">Cancels the reading.</param>
    /// <exception cref="InvalidOperationException">The store keeps tenants and the session has no transaction.</exception>
    /// <exception cref="NotSupportedException">A condition or a key of the query cannot be translated.</exception>
    public Task<IReadOnlyList<T>> ToListAsync(CancellationToken cancellationToken = default) =>
        _session.QueryAsync<T>(ToStatement(), cancellationToken);

    /// <summary>
    /// The first element or document the query answers, in the order of the query, or null when
    /// it answers none: the page of the query cut to one row.
    /// </summary>
    /// <param name="cancellationToken">Cancels the reading.</param>
    /// <exception cref="InvalidOperationException">The store keeps tenants and the session has no transaction.</exception>
    /// <exception cref="NotSupportedException">A condition or a key of the query cannot be translated.</exception>
    public async Task<T?> FirstAsync(CancellationToken cancellationToken = default) =>
        (await _session.QueryAsync<T>(_sql.Query(_type, _parts.Conditions, _parts.Keys, _parts.Offset, 1), cancellationToken)).FirstOrDefault();

    /// <summary>
    /// How many elements or documents the conditions of the query match. The keys and the page
    /// of the query do not reach the count: a page and its total are asked of one query.
    /// </summary>
    /// <param name="cancellationToken">Cancels the reading.</param>
    /// <exception cref="InvalidOperationException">The store keeps tenants and the session has no transaction.</exception>
    /// <exception cref="NotSupportedException">A condition of the query cannot be translated.</exception>
    public Task<long> CountAsync(CancellationToken cancellationToken = default) =>
        _session.CountAsync(_sql.Count(_type, _parts.Conditions), cancellationToken);

    private InfobaseQuery<T> Ordered(Expression<Func<T, object?>> key, bool descending)
    {
        ArgumentNullException.ThrowIfNull(key);
        if (_parts.Keys.Count > 0)
        {
            throw new InvalidOperationException(
                $"The query over the {_type.TypeName} '{_type.Name}' is ordered already: a key after the first goes by ThenBy or ThenByDescending.");
        }

        return new(_session, _sql, _type, _parts with { Keys = [(key, descending)] });
    }

    private InfobaseQuery<T> Added(Expression<Func<T, object?>> key, bool descending)
    {
        ArgumentNullException.ThrowIfNull(key);
        if (_parts.Keys.Count == 0)
        {
            throw new InvalidOperationException(
                $"The query over the {_type.TypeName} '{_type.Name}' has no first key: ThenBy and ThenByDescending come after OrderBy or OrderByDescending.");
        }

        return new(_session, _sql, _type, _parts with { Keys = [.. _parts.Keys, (key, descending)] });
    }
}
