namespace Infobase.Catalogs;

/// <summary>
/// An element that keeps a set of elements from being written, with the reason: the sentence
/// the write of that element alone would be refused with.
/// </summary>
public sealed class RefusedElement
{
    internal RefusedElement(Guid id, string reason, CatalogElement? element)
    {
        Id = id;
        Reason = reason;
        Element = element;
    }

    /// <summary>Id of the element.</summary>
    public Guid Id { get; }

    /// <summary>Why the element is refused: a sentence that names the element and the check it failed.</summary>
    public string Reason { get; }

    /// <summary>The element as it was given to the write, or null for a delete, which takes ids.</summary>
    public CatalogElement? Element { get; }
}
