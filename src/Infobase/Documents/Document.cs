namespace Infobase.Documents;

/// <summary>
/// Base class of a document of a document kind. Its standard attributes are stored by every
/// document kind the same way: the date, the posted flag and the deletion mark; the number only
/// where the kind has numbers.
/// </summary>
public abstract class Document : IReferenceTarget
{
    /// <summary>
    /// Id of the document: the key of its table, and what the recorder of its movements holds.
    /// A document written with none gets one before it is inserted.
    /// </summary>
    public Guid Id { get; set; }

    /// <summary>
    /// Number of the document. Only a document kind with numbers stores it. A document written
    /// without one gets the next number of its period, and the number is set on the object.
    /// </summary>
    public string? Number { get; set; }

    /// <summary>
    /// Prefix of the number the library gives a document of a document kind with numbers written
    /// without one: the number follows it in all the digits the number has left. Null by
    /// default: the number fills the number of the document. Only an insert into a document kind
    /// with numbers reads it; it is no column, no reader answers it, and every other write
    /// leaves it out.
    /// </summary>
    public string? NumberPrefix { get; set; }

    /// <summary>
    /// Date and time of the document, to a second: a write truncates what stands below. A
    /// document is not written without one. It is written as it is given, and a record set of a
    /// posting which names no period takes it for its period.
    /// </summary>
    public DateTimeOffset Date { get; set; }

    /// <summary>
    /// Whether the document is posted: its movements are in the registers. The library sets it
    /// with <c>PostAsync</c> alone, and clears it with <c>UnpostAsync</c> and with
    /// <c>SetDeletionMarkAsync</c>: an inserted document is never posted whatever the object
    /// says, and an update never changes it.
    /// </summary>
    public bool Posted { get; set; }

    /// <summary>
    /// Whether the document is marked for deletion. The library sets it with
    /// <c>SetDeletionMarkAsync</c>: setting the mark takes the movements of the document from the
    /// registers and clears <see cref="Posted"/>, and clearing it brings nothing back, as a
    /// posting writes the movements again. A marked document cannot be posted. A marked document
    /// is read like any other.
    /// </summary>
    public bool DeletionMark { get; set; }

    /// <summary>
    /// The version of the document as it was read, which an update checks: the document is
    /// written only while the stored one is still of this version. A document that was not read
    /// has none, and an update refuses it; an insert sets it.
    /// </summary>
    public long Version { get; set; }

    /// <summary>The id of the document, which the recorder of a record set holds.</summary>
    /// <param name="document">The document whose movements the set holds.</param>
    public static implicit operator Guid(Document document) => document.Id;
}
