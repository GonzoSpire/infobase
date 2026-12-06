namespace Infobase.Catalogs;

/// <summary>
/// A field that refers to an element of a catalog: the records or the elements that hold its id
/// in that field, and how many of them do. What <c>UsedByAsync</c> answers, one per field that
/// refers to the element at least once.
/// </summary>
public sealed class ElementUse
{
    /// <summary>
    /// Whether a register refers to the element, by its records; false when a catalog does, by
    /// its elements. A register and a catalog may share a name.
    /// </summary>
    public bool IsRegister { get; set; }

    /// <summary>Name of the register or of the catalog whose records or elements refer to the element.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>
    /// The property of the record class or of the element class which is the reference, as the
    /// application names it: the condition of a reader of the register or of the catalog selects
    /// the rows by it.
    /// </summary>
    public string Field { get; set; } = string.Empty;

    /// <summary>How many records or elements hold the id of the element in the field.</summary>
    public long Count { get; set; }
}
