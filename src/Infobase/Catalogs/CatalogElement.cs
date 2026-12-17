namespace Infobase.Catalogs;

/// <summary>
/// Base class of an element of a catalog. Its standard attributes are stored by every catalog
/// the same way, and which of them a catalog stores follows from its attribute: the code, the
/// description, the parent, the kind and the owner. The name of a predefined element follows
/// from the declarations of the class.
/// </summary>
public abstract class CatalogElement : IReferenceTarget
{
    /// <summary>
    /// Id of the element: the key of its table. An element written with none gets one before
    /// it is inserted.
    /// </summary>
    public Guid Id { get; set; }

    /// <summary>
    /// Code of the element. Only a catalog with a code stores it. In a catalog with
    /// autonumbering an element written without one gets the next of its code series, and the
    /// code is set on the object.
    /// </summary>
    public string? Code { get; set; }

    /// <summary>
    /// Prefix of the code the library gives an element of a catalog with autonumbering written
    /// without a code: the number follows it in all the digits the code has left. Null by
    /// default: the number fills the code. Only an insert into a catalog with autonumbering
    /// reads it; a catalog without autonumbering stores no prefix, and it is left out there.
    /// </summary>
    public string? CodePrefix { get; set; }

    /// <summary>Description of the element. Only a catalog with a description stores it.</summary>
    public string? Description { get; set; }

    /// <summary>
    /// Parent of the element: a group in a hierarchy of groups and elements, an element in a
    /// hierarchy of elements. Null at the root. Only a hierarchical catalog stores it.
    /// </summary>
    public Guid? Parent { get; set; }

    /// <summary>
    /// Whether the element is a group. Only a catalog with a hierarchy of groups and elements
    /// stores it, and a stored element cannot change it.
    /// </summary>
    public bool IsGroup { get; set; }

    /// <summary>
    /// Owner of the element: an element of the owner of the catalog. Only an owned catalog
    /// stores it, and there every element and group has one.
    /// </summary>
    public Guid? Owner { get; set; }

    /// <summary>
    /// Whether the element is marked for deletion. The library sets it with
    /// <c>SetDeletionMarkAsync</c>: an inserted element is never marked, and an update does not
    /// change it. A marked element is read like any other.
    /// </summary>
    public bool DeletionMark { get; set; }

    /// <summary>
    /// Name of the predefined element the element is, or null when it is not predefined. Only a
    /// catalog that declares predefined elements stores it, and the library sets it alone, with
    /// <c>WritePredefinedAsync</c>: an insert stores none whatever the object says, and an update
    /// never changes it. A predefined element is neither deleted nor marked for deletion.
    /// </summary>
    public string? Predefined { get; set; }

    /// <summary>
    /// The version of the element as it was read, which an update checks: the element is written
    /// only while the stored one is still of this version. An element that was not read has
    /// none, and an update refuses it; an insert sets it.
    /// </summary>
    public long Version { get; set; }
}
