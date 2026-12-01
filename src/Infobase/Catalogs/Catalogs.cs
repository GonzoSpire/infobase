namespace Infobase.Catalogs;

/// <summary>Hierarchy of a catalog: what stands above an element.</summary>
public enum CatalogHierarchy
{
    /// <summary>No hierarchy: every element is at the root.</summary>
    None,

    /// <summary>
    /// Hierarchy of groups and elements: only a group can be a parent, and an element is a group
    /// when its <c>IsGroup</c> is true.
    /// </summary>
    GroupsAndElements,

    /// <summary>Hierarchy of elements: an element can be the parent of another. There are no groups.</summary>
    Elements,
}

/// <summary>The scope in which the codes of a catalog are unique.</summary>
public enum CodeSeries
{
    /// <summary>The codes are not checked for uniqueness.</summary>
    None,

    /// <summary>A code is unique in the whole catalog.</summary>
    WholeCatalog,

    /// <summary>A code is unique among the elements of one owner. The catalog has an owner.</summary>
    WithinOwner,

    /// <summary>
    /// A code is unique among the elements of one parent, and the elements of the root share one
    /// series. The catalog is hierarchical.
    /// </summary>
    WithinParent,
}
