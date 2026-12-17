namespace Infobase.Catalogs;

/// <summary>
/// A field that refers to an element of a catalog or to a document of a document kind: the
/// records, the elements or the documents that hold its id in that field, and how many of them
/// do. What <c>UsedByAsync</c> answers, one per field that refers to it at least once. The
/// name is the element's: a document is referred to the same way.
/// </summary>
public sealed class ElementUse
{
    /// <summary>
    /// Whether a register refers to it, by its records; false when a catalog or a document kind
    /// does, by its elements or its documents. A register and a catalog may share a name.
    /// </summary>
    public bool IsRegister { get; set; }

    /// <summary>Name of the register, of the catalog or of the document kind whose records, elements or documents refer to it.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>
    /// The property of the record class, of the element class or of the document class which is
    /// the reference, as the application names it: the condition of a reader of the register, of
    /// the catalog or of the document kind selects the rows by it. For the records of a register
    /// which declares the document kind of the document it is <c>Recorder</c>.
    /// </summary>
    public string Field { get; set; } = string.Empty;

    /// <summary>How many records, elements or documents hold the id in the field.</summary>
    public long Count { get; set; }
}
