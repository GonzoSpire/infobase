namespace Infobase.Catalogs;

/// <summary>
/// A set of elements of a catalog that was not written: a set is written as a whole or not at
/// all, and every element that kept it from being written is named with its reason. Nothing of
/// the set reached the table, in the transaction of the caller as elsewhere.
/// </summary>
public sealed class CatalogWriteException : InvalidOperationException
{
    // The message carries the first reasons; the rest are in Refused.
    private const int ReasonsInMessage = 10;

    internal CatalogWriteException(string catalogName, int count, IReadOnlyList<RefusedElement> refused)
        : base(Sentence(catalogName, count, refused))
    {
        CatalogName = catalogName;
        Refused = refused;
    }

    /// <summary>Name of the catalog the set was written to.</summary>
    public string CatalogName { get; }

    /// <summary>
    /// Every reason a set was refused for, in the order of the set: an element that fails more
    /// than one check is named more than once.
    /// </summary>
    public IReadOnlyList<RefusedElement> Refused { get; }

    // The message of the exception: what was not written, how many elements are refused, and their reasons.
    private static string Sentence(string catalogName, int count, IReadOnlyList<RefusedElement> refused)
    {
        var elements = refused.Select(element => element.Id).Distinct().Count();
        return $"Nothing was written to the catalog '{catalogName}': {elements} of {count} {(count == 1 ? "element" : "elements")} {(elements == 1 ? "is" : "are")} refused. "
            + string.Join(" ", refused.Take(ReasonsInMessage).Select(element => element.Reason))
            + (refused.Count > ReasonsInMessage ? $" And {refused.Count - ReasonsInMessage} more, each named by Refused." : string.Empty);
    }
}
