namespace Infobase.Catalogs;

/// <summary>
/// A predefined element of a catalog, as its element class declares it: the element a write
/// of the predefined elements copies, and the names of its parent and of its owner among the
/// predefined elements.
/// </summary>
public sealed class PredefinedElement
{
    internal PredefinedElement(string name, CatalogElement element, string? parent, string? owner)
    {
        Name = name;
        Element = element;
        Parent = parent;
        Owner = owner;
    }

    /// <summary>
    /// Name of the predefined element: the name of the property that declares it. It is the name
    /// the element is read by, and the name that tells a stored one from a declaration.
    /// </summary>
    public string Name { get; }

    /// <summary>
    /// The element as its property answered it when the store was built. It is never written
    /// itself: every write of the predefined elements writes a copy of it. The model keeps the
    /// object as it is, and what is changed on it after the store was built, the next write
    /// copies.
    /// </summary>
    public CatalogElement Element { get; }

    /// <summary>
    /// Name of the predefined element that is the parent of this one, or null when its parent is
    /// not one of them.
    /// </summary>
    public string? Parent { get; }

    /// <summary>
    /// Name of the predefined element of the owner of the catalog that owns this one, or null
    /// when its owner is not one of them.
    /// </summary>
    public string? Owner { get; }
}
