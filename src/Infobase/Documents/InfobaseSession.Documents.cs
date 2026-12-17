using System.Data;
using System.Globalization;
using System.Numerics;
using Infobase.Documents;
using Infobase.Registers;
using Npgsql;

namespace Infobase;

public sealed partial class InfobaseSession
{
    /// <summary>
    /// The body of <c>InsertAsync</c> for a document, as the public method documents it: the
    /// class of the document is a document kind of the store.
    /// </summary>
    private async Task InsertDocumentAsync(DocumentDefinition kind, Document document, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        Prepare(kind, document, inserting: true);

        // The transaction is the session's or the caller's: an error of the database aborts it.
        var inTransaction = Transaction is not null;
        await RunInTransactionAsync(async token =>
        {
            try
            {
                await NumberAsync(kind, document, token);

                // The statement answers the version of the new row: no row means that a check failed.
                if (await ExecuteScalarAsync(_store.Sql.Insert(kind, document, posted: false), token) is not long version)
                {
                    throw await RefusedAsync(kind, document, inserting: true, token);
                }

                document.Version = version;
            }
            catch (PostgresException exception) when (exception.SqlState == UniqueViolation)
            {
                throw NotUnique(kind, document, exception, inTransaction);
            }
        }, cancellationToken);
    }

    /// <summary>
    /// The body of <c>UpdateAsync</c> for a document, as the public method documents it: the
    /// class of the document is a document kind of the store.
    /// </summary>
    private async Task UpdateDocumentAsync(DocumentDefinition kind, Document document, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        Prepare(kind, document, inserting: false);

        // The transaction is the session's or the caller's: an error of the database aborts it.
        var inTransaction = Transaction is not null;
        await RunInTransactionAsync(async token =>
        {
            try
            {
                // The statement answers the version of the written row: no row means that a check failed.
                if (await ExecuteScalarAsync(_store.Sql.Update(kind, document, posted: null), token) is not long version)
                {
                    throw await RefusedAsync(kind, document, inserting: false, token);
                }

                document.Version = version;
            }
            catch (PostgresException exception) when (exception.SqlState == UniqueViolation)
            {
                throw NotUnique(kind, document, exception, inTransaction);
            }
        }, cancellationToken);
    }

    /// <summary>
    /// The body of <c>DeleteAsync</c> for a document, as the public method documents it: the
    /// class is a document kind of the store. The document goes first, and its movements follow.
    /// </summary>
    private async Task DeleteDocumentAsync(DocumentDefinition kind, Guid id, long version, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        await RunInTransactionAsync(async token =>
        {
            // The document is written first: a refusal of its statement leaves the registers as they were.
            if (await ExecuteRowsAsync(_store.Sql.Delete(kind, id, version), token) == 0)
            {
                throw GoneOrChanged(kind, id, await ReadFlagsAsync(_store.Sql.RowRefusals(kind, id, version), token))
                    ?? new InvalidOperationException(NotWritten(kind, id));
            }

            foreach (var register in kind.Registers)
            {
                await TakeMovementsAsync(register, id, token);
            }
        }, cancellationToken);
    }

    /// <summary>
    /// The body of <c>SetDeletionMarkAsync</c> for a document, as the public method documents
    /// it: the class is a document kind of the store. Setting the mark takes the movements of the
    /// document; clearing it brings nothing back.
    /// </summary>
    private async Task SetDocumentDeletionMarkAsync(
        DocumentDefinition kind,
        Guid id,
        bool mark,
        long version,
        CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        await RunInTransactionAsync(async token =>
        {
            // The document is written first: a refusal of its statement leaves the registers as they were.
            if (await ExecuteRowsAsync(_store.Sql.SetDeletionMark(kind, id, mark, version), token) == 0)
            {
                var flags = await ReadFlagsAsync(_store.Sql.RowRefusals(kind, id, version), token);
                throw GoneOrChanged(kind, id, flags) ?? new InvalidOperationException($"The document '{id}' was not changed in the document kind '{kind.Name}'.");
            }

            if (mark)
            {
                foreach (var register in kind.Registers)
                {
                    await TakeMovementsAsync(register, id, token);
                }
            }
        }, cancellationToken);
    }

    /// <summary>
    /// The first document of a document kind with the number, in the order of the document kind,
    /// or null when there is none. Where the numbers of the document kind are unique within a
    /// period, the document is looked for in the period of the date given, and any date of the
    /// period does: the numbers are unique there, so the answer is the document. In a document
    /// kind whose numbers are unique across it, the first in the order of the kind comes back.
    /// </summary>
    /// <typeparam name="T">Document class of the document kind.</typeparam>
    /// <param name="number">The number of the document.</param>
    /// <param name="date">The date of the document, or of any moment of its period of the number; it is needed where the numbers are unique within a period.</param>
    /// <param name="cancellationToken">Cancels the reading.</param>
    /// <exception cref="InvalidOperationException">
    /// The document kind has no number, or its numbers are unique within a period and no date is
    /// given; or the store keeps tenants and the session has no transaction.
    /// </exception>
    public async Task<T?> FindByNumberAsync<T>(string number, DateTimeOffset? date = null, CancellationToken cancellationToken = default)
        where T : Document
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return (await QueryAsync<T>(_store.Sql.FindByNumber<T>(number, date), cancellationToken)).FirstOrDefault();
    }

    /// <summary>
    /// Posts a document: writes the document and the record sets of the posting together, in
    /// one transaction, and sets <c>Posted</c> on the object. A new document is inserted as it
    /// is posted; a stored one is written as an update writes it, with the version it was read
    /// with. The recorder of every set is the document, and a set which names no period takes
    /// the <c>Date</c> of the document. Only a register which declares the document kind among
    /// its recorders takes a set of the posting: every such register is written by the set of
    /// it the posting holds, and the movements the document had in the others go. When anything
    /// is refused nothing is written, in the transaction of the caller too: every set is
    /// checked, and its references are read, before the first statement of the write. A
    /// document marked for deletion is not posted. In a document kind with numbers a new
    /// document written without one gets the next number of the period of its date, as an
    /// insert gives it.
    /// </summary>
    /// <param name="posting">
    /// The document and its record sets. A posting with no set takes the movements of the
    /// document from every register which declares its document kind, and the document is
    /// posted with none.
    /// </param>
    /// <param name="cancellationToken">Cancels the posting.</param>
    /// <exception cref="ArgumentNullException"><paramref name="posting"/> is null.</exception>
    /// <exception cref="InvalidOperationException">
    /// The class of the document is not a document kind of the store, or a set is of a class
    /// which is not a register of the store. Nothing is written: a set is of a register the
    /// document kind does not write, or the posting has two sets of one register; a set cannot
    /// be written, as <c>WriteAsync</c> refuses one; the document is marked for deletion, has
    /// no date, or has a number which is empty, too long or not unique; or a requisite which is
    /// a reference names no stored element or document. The document is to be numbered in a
    /// transaction of another isolation level than ReadCommitted. Or another session stored the
    /// id of the document meanwhile; inside a transaction the sentence says that the
    /// transaction is aborted.
    /// </exception>
    public async Task PostAsync(Posting posting, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(posting);
        ObjectDisposedException.ThrowIf(_disposed, this);
        var document = posting.Document;
        var kind = _store.Model.GetDocument(document.GetType());
        var inserting = document.Version == 0;
        Prepare(kind, document, inserting);

        // A marked document is not posted: its movements were taken when it was marked, and they come back by a posting after the mark is cleared.
        if (document.DeletionMark)
        {
            throw new InvalidOperationException(
                $"The document '{document.Id}' of the document kind '{kind.Name}' is marked for deletion and cannot be posted: clear the mark first.");
        }

        var registers = new List<RegisterDefinition>(posting.Sets.Count);
        foreach (var set in posting.Sets)
        {
            var register = _store.Model.Find(set.RecordType)
                ?? throw new InvalidOperationException($"'{set.RecordType.FullName}' is not a register of this store. Add it with Register<T>() or RegisterFrom().");
            if (!register.Recorders.Contains(kind))
            {
                throw new InvalidOperationException(
                    $"The document kind '{kind.Name}' does not write the register '{register.Name}': a register declares in Recorders the document kinds whose documents write it.");
            }

            if (registers.Contains(register))
            {
                throw new InvalidOperationException(
                    $"The posting of the document '{document.Id}' has more than one set of the register '{register.Name}': one set, one register.");
            }

            // The movements of every set belong to the document, and a set which names no period takes its date.
            set.Recorder = document.Id;
            set.TakeDate(document.Date, register.IsPeriodic);
            registers.Add(register);
        }

        // Every set is prepared before anything is written, so that a refusal of one leaves the document and the registers as they were.
        foreach (var set in posting.Sets)
        {
            await set.PrepareAsync(this, cancellationToken);
        }

        // The transaction is the session's or the caller's: an error of the database aborts it.
        var inTransaction = Transaction is not null;
        await RunInTransactionAsync(async token =>
        {
            try
            {
                await NumberAsync(kind, document, token);

                // The document is written first: its statement checks the version and holds the row to the end of the transaction, and its refusal leaves the registers as they were.
                var statement = inserting ? _store.Sql.Insert(kind, document, posted: true) : _store.Sql.Update(kind, document, posted: true);
                if (await ExecuteScalarAsync(statement, token) is not long version)
                {
                    throw await RefusedAsync(kind, document, inserting, token);
                }

                document.Version = version;
                document.Posted = true;
                foreach (var set in posting.Sets)
                {
                    await set.WriteAsync(this, token);
                }

                // A register the kind writes which the posting gives no set loses the movements the document had.
                foreach (var register in kind.Registers.Where(register => !registers.Contains(register)))
                {
                    await TakeMovementsAsync(register, document.Id, token);
                }
            }
            catch (PostgresException exception) when (exception.SqlState == UniqueViolation)
            {
                throw NotUnique(kind, document, exception, inTransaction);
            }
        }, cancellationToken);
    }

    /// <summary>
    /// Unposts a document: its movements go from every register which declares its document
    /// kind, with the totals of a register that keeps them corrected, and <c>Posted</c> is
    /// cleared. The document itself stays, with its number, its date and its requisites. A
    /// document which is not posted loses nothing, and its flag is cleared again. A marked
    /// document is unposted, as an update writes it. A version other than zero makes the
    /// unposting refuse the document when the stored one is of another version, as an update does.
    /// </summary>
    /// <typeparam name="T">Document class of the document kind.</typeparam>
    /// <param name="id">Id of the document.</param>
    /// <param name="version">The version of the document as it was read, or zero not to check it.</param>
    /// <param name="cancellationToken">Cancels the unposting.</param>
    /// <exception cref="InvalidOperationException">Nothing is changed: the document is not stored or is of another version.</exception>
    public async Task UnpostAsync<T>(Guid id, long version = 0, CancellationToken cancellationToken = default)
        where T : Document
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var kind = _store.Model.GetDocument(typeof(T));
        await RunInTransactionAsync(async token =>
        {
            // The document is written first: a refusal of its statement leaves the registers as they were.
            if (await ExecuteRowsAsync(_store.Sql.SetPosted(kind, id, posted: false, version), token) == 0)
            {
                var flags = await ReadFlagsAsync(_store.Sql.RowRefusals(kind, id, version), token);
                throw GoneOrChanged(kind, id, flags) ?? new InvalidOperationException($"The document '{id}' was not unposted in the document kind '{kind.Name}'.");
            }

            foreach (var register in kind.Registers)
            {
                await TakeMovementsAsync(register, id, token);
            }
        }, cancellationToken);
    }

    /// <summary>
    /// Takes the movements of a document from a register which declares its document kind, by
    /// an empty set of the recorder: the records of the recorder go, and the totals of a register
    /// that keeps them are corrected. The recorder is not looked for: the document can be gone.
    /// </summary>
    private async Task TakeMovementsAsync(RegisterDefinition register, Guid recorder, CancellationToken cancellationToken)
    {
        // The record class is known at compile time nowhere but in the generic class: an empty set is made by reflection, and its recorder set through the interface.
        var set = (IRegisterSet)Activator.CreateInstance(typeof(RegisterSet<>).MakeGenericType(register.RecordType))!;
        set.Recorder = recorder;
        await set.PrepareAsync(this, cancellationToken);
        await set.WriteAsync(this, cancellationToken);
    }

    /// <summary>
    /// Checks that a document can be written, before the database is touched, and fills what a
    /// write fills: the id of a new document, the date to a second, and nothing of what the
    /// document kind does not store. The posted flag is the library's, and so is the mark: an
    /// insert stores neither whatever the object says. In a document kind with numbers a
    /// document left without a number stays without one: the write gives it the next of the
    /// period of its date. An update never numbers, so a stored document written without a
    /// number is refused.
    /// </summary>
    /// <exception cref="InvalidOperationException">The document cannot be written. Nothing reaches the database.</exception>
    internal static void Prepare(DocumentDefinition kind, Document document, bool inserting)
    {
        if (inserting)
        {
            // The id is set before the statement, so that the application can refer to the document right away.
            if (document.Id == Guid.Empty)
            {
                document.Id = Guid.NewGuid();
            }

            // The mark is set by SetDeletionMarkAsync alone, and the flag by PostAsync and UnpostAsync alone.
            document.Posted = false;
            document.DeletionMark = false;
        }
        else if (document.Id == Guid.Empty)
        {
            throw new InvalidOperationException(
                $"The document of the document kind '{kind.Name}' has no id: an update writes a stored document. Set its Id, or insert it.");
        }
        else if (document.Version == 0)
        {
            throw new InvalidOperationException(
                $"The document '{document.Id}' of the document kind '{kind.Name}' has no version: an update writes a document as it was read. "
                + "Read it first, change it, then write it.");
        }

        if (document.Date == default)
        {
            throw new InvalidOperationException(
                $"The document '{document.Id}' of the document kind '{kind.Name}' has no date: every document has one.");
        }

        // A date is kept to a second, as the period of a record is rounded to one: what stands below is not stored, and an object which keeps it would not be the row it was read from.
        document.Date = new DateTimeOffset(document.Date.Ticks - document.Date.Ticks % TimeSpan.TicksPerSecond, document.Date.Offset);

        if (!kind.HasNumbers)
        {
            document.Number = null;
            document.NumberPrefix = null;
        }
        else if (string.IsNullOrEmpty(document.Number))
        {
            if (inserting)
            {
                // The write numbers the document after its prefix: at least one digit of the number is left for the number.
                document.NumberPrefix = string.IsNullOrEmpty(document.NumberPrefix) ? null : document.NumberPrefix;
                if (document.NumberPrefix is { } prefix && prefix.Length >= kind.NumberLength)
                {
                    throw new InvalidOperationException(
                        $"The prefix '{prefix}' of the number of the document '{document.Id}' leaves no digit in the number of the document kind '{kind.Name}', "
                        + $"which has at most {kind.NumberLength} characters.");
                }
            }
            else
            {
                throw new InvalidOperationException(
                    $"The document kind '{kind.Name}' has numbers, and the number of the document '{document.Id}' is empty: "
                    + "every document of a document kind with numbers has one.");
            }
        }
        else if (document.Number.Length > kind.NumberLength)
        {
            throw new InvalidOperationException(
                $"The number '{document.Number}' of the document '{document.Id}' has {document.Number.Length} characters; "
                + $"the number of the document kind '{kind.Name}' has at most {kind.NumberLength}.");
        }
    }

    /// <summary>
    /// Gives a number to a document written without one, inside the transaction of the write:
    /// locks the number series of the period of its date, reads the greatest number stored
    /// under its prefix in the period, and numbers the document after it. The greatest number
    /// is read in a statement of its own, after the lock, so that it is what the transaction
    /// before it committed: two writes never take one number.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// The transaction of the session is of another isolation level than ReadCommitted, or the
    /// document cannot be numbered.
    /// </exception>
    private async Task NumberAsync(DocumentDefinition kind, Document document, CancellationToken cancellationToken)
    {
        if (!kind.HasNumbers || document.Number is not null)
        {
            return;
        }

        // Under another isolation level the greatest number would be read as of the start of the transaction, not as it stands after the wait for the lock.
        RequireReadCommitted(kind);
        await ExecuteAsync(_store.Sql.LockNumberSeries(kind, document.Date), cancellationToken);
        var prefix = document.NumberPrefix ?? string.Empty;
        var greatest = await ReadGreatestNumberAsync(_store.Sql.GreatestNumbers(kind, prefix, document.Date), cancellationToken);

        // A number of another form stands above the numbered ones of its prefix: the period is read again, for the numbered form alone.
        if (greatest is { } other && NumberOf(kind, prefix, other) is null)
        {
            greatest = await ReadGreatestNumberAsync(_store.Sql.GreatestExactNumbers(kind, prefix, document.Date), cancellationToken);
        }

        var digits = kind.NumberLength - prefix.Length;
        var number = (greatest is { } stored ? NumberOf(kind, prefix, stored) ?? BigInteger.Zero : BigInteger.Zero) + 1;
        if (number >= BigInteger.Pow(10, digits))
        {
            throw new InvalidOperationException(Exhausted(kind, document, digits));
        }

        document.Number = prefix + number.ToString(CultureInfo.InvariantCulture).PadLeft(digits, '0');
    }

    /// <summary>Reads the greatest number a statement of the numbering answers, or null when it answers no row.</summary>
    private async Task<string?> ReadGreatestNumberAsync(SqlStatement statement, CancellationToken cancellationToken) =>
        await ExecuteScalarAsync(statement, cancellationToken) as string;

    // The number of a number of the form the library gives, the prefix and digits in all the remaining digits; null for one of any other form.
    private static BigInteger? NumberOf(DocumentDefinition kind, string prefix, string? number)
    {
        if (number is null || number.Length != kind.NumberLength || !number.StartsWith(prefix, StringComparison.Ordinal))
        {
            return null;
        }

        var digits = number[prefix.Length..];
        return digits.All(char.IsAsciiDigit) ? BigInteger.Parse(digits, CultureInfo.InvariantCulture) : null;
    }

    // A document is numbered after the greatest number stored, which is read after a wait for the lock of its series: under another isolation level the read would not see what was committed during the wait, and the number would not be unique.
    private void RequireReadCommitted(DocumentDefinition kind)
    {
        if (Transaction is { IsolationLevel: not (IsolationLevel.ReadCommitted or IsolationLevel.ReadUncommitted) })
        {
            throw new InvalidOperationException(
                $"The document kind '{kind.Name}' gives numbers to documents written without one, which reads the greatest number stored before it writes: "
                + "number its documents in a transaction of the isolation level ReadCommitted.");
        }
    }

    private static string Exhausted(DocumentDefinition kind, Document document, int digits) =>
        $"The document '{document.Id}' cannot be numbered in the period of its date in the document kind '{kind.Name}': "
        + $"every number of {digits} {(digits == 1 ? "digit" : "digits")}"
        + (document.NumberPrefix is { } prefix ? $" after the prefix '{prefix}'" : string.Empty) + " is taken.";

    /// <summary>
    /// The failure that made an insert or an update of a document answer no row. The statement
    /// carries its checks and tells nothing more, so the database is asked which one failed.
    /// </summary>
    private async Task<Exception> RefusedAsync(
        DocumentDefinition kind,
        Document document,
        bool inserting,
        CancellationToken cancellationToken)
    {
        var flags = await ReadFlagsAsync(_store.Sql.Refusals(kind, document), cancellationToken);
        // The statement answered no row, and when every check passes now it was refused for what the database no longer shows.
        return new InvalidOperationException(Refusal(kind, document, inserting, flags) ?? NotWritten(kind, document.Id));
    }

    /// <summary>
    /// The first check a document fails, as the sentence that names it; null when every check
    /// passes. The flags are those of <c>Sql.Refusals</c> of a document.
    /// </summary>
    private string? Refusal(DocumentDefinition kind, Document document, bool inserting, Dictionary<string, object> flags)
    {
        if (!inserting && !Flag(flags, "stored"))
        {
            return NotStored(kind, document.Id);
        }

        if (!inserting && !Flag(flags, "unchanged"))
        {
            return Changed(kind, document.Id);
        }

        return RequisiteNotStored(kind, document, flags);
    }

    // The first requisite of a document which is a reference and names no stored element or document, as the sentence that names it. Null when everyone does, and when the store checks no references: its statements carry no flag of a reference.
    private string? RequisiteNotStored(DocumentDefinition kind, Document document, Dictionary<string, object> flags)
    {
        foreach (var field in kind.Requisites.Where(field => field.Reference is not null))
        {
            var column = field.ColumnName + "_exists";
            if (flags.ContainsKey(column) && !Flag(flags, column))
            {
                var target = _store.Model.ReferenceTarget(field.Reference!);
                return $"The requisite '{field.PropertyName}' of the document '{document.Id}' names the {target.Noun} "
                    + $"'{ReferenceType.IdOf(field.Property.GetValue(document))}' of the {target.TypeName} '{target.Name}', "
                    + "which is not stored.";
            }
        }

        return null;
    }

    // The failure that made a delete, a mark or an unposting of a document by id answer no row: the document is gone, or is not of the version given.
    private static InvalidOperationException? GoneOrChanged(DocumentDefinition kind, Guid id, Dictionary<string, object> flags) =>
        !Flag(flags, "stored") ? new InvalidOperationException(NotStored(kind, id))
        : flags.ContainsKey("unchanged") && !Flag(flags, "unchanged") ? new InvalidOperationException(Changed(kind, id))
        : null;

    private static string NotStored(DocumentDefinition kind, Guid id) =>
        $"The document '{id}' is not stored in the document kind '{kind.Name}'.";

    private static string Changed(DocumentDefinition kind, Guid id) =>
        $"The document '{id}' of the document kind '{kind.Name}' was changed by another session since it was read: "
        + "read it again and repeat the change.";

    private static string NotWritten(DocumentDefinition kind, Guid id) =>
        $"The document '{id}' was not written to the document kind '{kind.Name}'.";

    /// <summary>
    /// A violation of the primary key or of the index of the numbers of a document kind, as a
    /// sentence: the statements alone answer the exception of PostgreSQL. In the transaction of
    /// the session or of the caller the violation aborted the transaction, and the sentence says so.
    /// </summary>
    private static InvalidOperationException NotUnique(DocumentDefinition kind, Document document, PostgresException exception, bool inTransaction)
    {
        var message = exception.ConstraintName switch
        {
            var constraint when constraint == "pk_" + kind.Name =>
                $"The document '{document.Id}' is already stored in the document kind '{kind.Name}': insert a new document, or update the stored one.",
            var constraint when constraint == "ux_" + kind.Name + "_number" =>
                $"The number '{document.Number}' of the document '{document.Id}' is not unique {Scope(kind, document.Date)}.",
            _ => $"The document '{document.Id}' of the document kind '{kind.Name}' is refused by the constraint '{exception.ConstraintName}' of its table.",
        };

        // An error of the database aborts the transaction: only a rollback can follow, and the sentence says so.
        if (inTransaction)
        {
            message += " The transaction is aborted: roll it back.";
        }

        return new InvalidOperationException(message, exception);
    }

    // Where the numbers of a document kind are unique, for the message of a number that is not: within the period of the date of the document, or across the whole kind.
    private static string Scope(DocumentDefinition kind, DateTimeOffset date) => kind.NumberPeriodicity switch
    {
        NumberPeriodicity.NonPeriodic => $"in the document kind '{kind.Name}'",
        var periodicity => $"among the documents of the {Unit(periodicity)} of the date {date:O} in the document kind '{kind.Name}'",
    };

    private static string Unit(NumberPeriodicity periodicity) => periodicity switch
    {
        NumberPeriodicity.Day => "day",
        NumberPeriodicity.Month => "month",
        NumberPeriodicity.Quarter => "quarter",
        _ => "year",
    };
}
