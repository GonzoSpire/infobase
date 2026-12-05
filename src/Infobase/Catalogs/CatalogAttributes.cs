namespace Infobase.Catalogs;

/// <summary>Marks an element class as a catalog and names its table.</summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class CatalogAttribute(string name) : Attribute
{
    /// <summary>
    /// Table name in the schema <c>cat</c>: a lowercase letter, then lowercase letters, digits or
    /// underscores, up to 53 characters. It names the table, its constraint and its indexes, and
    /// PostgreSQL cuts an identifier at 63 bytes.
    /// </summary>
    public string Name { get; } = name;

    /// <summary>Hierarchy of the catalog. None by default: a flat catalog.</summary>
    public CatalogHierarchy Hierarchy { get; init; }

    /// <summary>
    /// The element class of the owner of the catalog, marked with <see cref="CatalogAttribute"/>
    /// and added to the store. Null by default: the catalog is not owned. An owned catalog has
    /// one owner, and every element and group of it has an owner.
    /// </summary>
    public Type? Owner { get; init; }

    /// <summary>Maximum length of the code of an element. Zero by default: the catalog has no code.</summary>
    public int CodeLength { get; init; }

    /// <summary>Maximum length of the description of an element. 150 by default. Zero: no description.</summary>
    public int DescriptionLength { get; init; } = 150;

    /// <summary>
    /// The scope in which the codes of the catalog are unique. WholeCatalog by default; None is
    /// the only series of a catalog without a code.
    /// </summary>
    public CodeSeries CodeSeries { get; init; } = CodeSeries.WholeCatalog;

    /// <summary>
    /// Whether the library gives a code to an element written without one, a group too: the
    /// prefix of the element, <see cref="CatalogElement.CodePrefix"/>, and the next number of
    /// the code series in all the digits the code has left after the prefix. False by default:
    /// the application gives every code.
    /// </summary>
    public bool Autonumbering { get; init; }
}

/// <summary>
/// Marks a static property of an element class as a predefined element of the catalog. The
/// property answers an element of the class, as an insert takes it, and its name is the name
/// of the predefined element: the name it is read by, and the name that tells it from a
/// stored one. The declaration stands on the element class of the catalog alone: the
/// declarations of a base class are not inherited.
/// </summary>
[AttributeUsage(AttributeTargets.Property, Inherited = false)]
public sealed class PredefinedAttribute : Attribute
{
    /// <summary>
    /// Name of the predefined element of the catalog that is the parent of this one. Null by
    /// default, and then the <c>Parent</c> of the element is written as it is. Only a
    /// hierarchical catalog has parents.
    /// </summary>
    public string? Parent { get; init; }

    /// <summary>
    /// Name of the predefined element of the owner of the catalog that owns this one. Null by
    /// default, and then the <c>Owner</c> of the element is written as it is. Only an owned
    /// catalog has owners.
    /// </summary>
    public string? Owner { get; init; }
}
