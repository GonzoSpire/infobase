using System.Collections;
using Infobase.Registers;

namespace Infobase.Documents;

/// <summary>
/// A document with the record sets it is posted with. <c>PostAsync</c> writes them together, in
/// one transaction, and sets <c>Posted</c> on the document. The recorder of every set is the
/// document, and a set which names no period takes the <c>Date</c> of the document for its
/// period. Only a register which declares the document kind among its recorders takes a set of
/// the posting; in the other registers of the kind the movements the document had go.
/// </summary>
public sealed class Posting : IEnumerable
{
    private readonly List<IRegisterSet> _sets = [];

    /// <param name="document">The document to post: a new one, or one as it was read.</param>
    /// <exception cref="ArgumentNullException"><paramref name="document"/> is null.</exception>
    public Posting(Document document)
    {
        ArgumentNullException.ThrowIfNull(document);
        Document = document;
    }

    /// <summary>The document to post.</summary>
    public Document Document { get; }

    /// <summary>
    /// The posting with a record set of a register the document is posted with: the movements the
    /// document puts in that register. The recorder of the set is the document, whatever the set says.
    /// </summary>
    /// <typeparam name="T">Record class of the register.</typeparam>
    /// <param name="set">The records the document puts in the register. An empty set takes the movements the document had in it.</param>
    /// <exception cref="ArgumentNullException"><paramref name="set"/> is null.</exception>
    public Posting Add<T>(RegisterSet<T> set)
        where T : InformationRecord
    {
        ArgumentNullException.ThrowIfNull(set);
        _sets.Add(set);
        return this;
    }

    /// <summary>The record sets of the posting, in the order they were added.</summary>
    internal IReadOnlyList<IRegisterSet> Sets => _sets;

    // The collection initializer of a posting stands on it: new Posting(document) { set, set }.
    IEnumerator IEnumerable.GetEnumerator() => _sets.GetEnumerator();
}
