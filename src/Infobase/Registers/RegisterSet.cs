using System.Linq.Expressions;

namespace Infobase.Registers;

/// <summary>
/// What a record set is to a posting of a document, whatever its record class: the posting gives
/// every set the date of the document for the periods it names none, prepares them all before
/// anything is written, then writes them; and the movements of a document are taken from a
/// register by an empty set, made without knowing its record class at compile time.
/// </summary>
internal interface IRegisterSet
{
    /// <summary>Record class of the register of the set.</summary>
    Type RecordType { get; }

    /// <summary>The recorder that owns the set: the document, for the sets of a posting.</summary>
    Guid? Recorder { get; set; }

    /// <summary>Gives a period to the records which name none: the date of the document of the posting.</summary>
    /// <param name="date">The date of the document.</param>
    /// <param name="periodic">Whether the register stores a period: an accumulation register and a periodic information register do.</param>
    void TakeDate(DateTimeOffset date, bool periodic);

    /// <summary>
    /// Prepares the set as <c>WriteAsync</c> does, and reads its references and its recorder, so
    /// that every refusal of it comes before anything is written.
    /// </summary>
    Task PrepareAsync(InfobaseSession session, CancellationToken cancellationToken);

    /// <summary>Writes a prepared set, in the transaction of the session or of the caller.</summary>
    Task WriteAsync(InfobaseSession session, CancellationToken cancellationToken);
}

/// <summary>A set of records of one register written in one call, like a record set of 1C:Enterprise.</summary>
/// <typeparam name="T">Record class of the register.</typeparam>
public sealed class RegisterSet<T> : IRegisterSet
    where T : InformationRecord
{
    /// <summary>Records of the set. They are written in this order; line numbers start from 1.</summary>
    public List<T> Records { get; } = [];

    /// <summary>
    /// Recorder that owns the set. Required for registers subordinate to a recorder; a document
    /// converts to it, <c>Recorder = sale</c>. A register which declares its recorders takes a
    /// stored document of one of them, in a store that checks references.
    /// </summary>
    public Guid? Recorder { get; set; }

    /// <summary>
    /// Period of the set. An accumulation register has one period for all its records, so it is
    /// taken from here, and a set with records needs it; an information register takes the period
    /// of every record, and a period set here is refused. A set of a posting which names no
    /// period takes the date of the document.
    /// </summary>
    public DateTimeOffset Period { get; set; }

    /// <summary>
    /// Condition on the fields of the record. Only for an information register with independent
    /// write mode: the stored records that match it are deleted before the records of the set
    /// are written.
    /// </summary>
    public Expression<Func<T, bool>>? Filter { get; set; }

    Type IRegisterSet.RecordType => typeof(T);

    void IRegisterSet.TakeDate(DateTimeOffset date, bool periodic)
    {
        // The date of the document is the period of its movements where a set names none: one for the set of an accumulation register, one per record elsewhere.
        if (Period == default && typeof(AccumulationRecord).IsAssignableFrom(typeof(T)))
        {
            Period = date;
        }

        if (periodic)
        {
            foreach (var record in Records.Where(record => record.Period == default))
            {
                record.Period = date;
            }
        }
    }

    Task IRegisterSet.PrepareAsync(InfobaseSession session, CancellationToken cancellationToken) =>
        session.PrepareSetForPostingAsync(this, cancellationToken);

    Task IRegisterSet.WriteAsync(InfobaseSession session, CancellationToken cancellationToken) =>
        session.WritePreparedAsync(this, cancellationToken);
}
