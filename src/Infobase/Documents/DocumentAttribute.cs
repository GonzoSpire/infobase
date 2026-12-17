namespace Infobase.Documents;

/// <summary>Marks a document class as a document kind and names its table.</summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class DocumentAttribute(string name) : Attribute
{
    /// <summary>
    /// Table name in the schema <c>doc</c>: a lowercase letter, then lowercase letters, digits or
    /// underscores, up to 53 characters: it names the table and its indexes, and PostgreSQL cuts
    /// an identifier at 63 bytes.
    /// </summary>
    public string Name { get; } = name;

    /// <summary>
    /// Maximum length of the number of a document, a string. Zero: the document kind has no
    /// numbers, and a document of it stores none.
    /// </summary>
    public int NumberLength { get; init; }

    /// <summary>
    /// The period within which the numbers of the documents are unique and numbered, cut from
    /// the <c>Date</c> of a document in the zone of the store. A document written without a number
    /// gets the next one of the period of its date: as in 1C:Enterprise, where the numbering of a
    /// year starts again from 1. <see cref="NumberPeriodicity.NonPeriodic"/>, the default, is the
    /// whole document kind.
    /// </summary>
    public NumberPeriodicity NumberPeriodicity { get; init; }
}
