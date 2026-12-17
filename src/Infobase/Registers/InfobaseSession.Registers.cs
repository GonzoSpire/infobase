using System.Data;
using System.Globalization;
using System.Linq.Expressions;
using Npgsql;
using Infobase.Registers;

namespace Infobase;

public sealed partial class InfobaseSession
{
    // The rows of the totals a write corrects go to PostgreSQL in batches, each well under its limit of parameters.
    private const int TotalsRowsInAStatement = 1000;

    /// <summary>
    /// Writes a set of records. A register subordinate to a recorder loses the records of that
    /// recorder first; a register with independent write mode replaces the stored records with the
    /// keys of the written ones, and those matching the filter of the set. A register that
    /// keeps totals gets them corrected by the difference between the records of the set and the
    /// records they replace. In a store that checks references, the references of the set are read
    /// before anything is written, and the set is refused while one names no stored element, and
    /// while the recorder of a register which declares its recorders names no stored document of
    /// them. The rules of the time zone of the store are read from PostgreSQL once, before the
    /// first period is rounded: a write which rounds no period reads none.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// The set cannot be written: a register subordinate to a recorder has no <c>Recorder</c>, an
    /// independent register has one, two records share one key, a dimension of a record is null
    /// where the register has independent write mode or keeps totals, a record of a periodic
    /// information register or the set of an accumulation register has no period, or the set of
    /// an information register has one. Nothing reaches the database.
    /// Or, in a store that checks references, a reference of a record names no stored element of
    /// its catalog or no stored document of its document kind, or the recorder of the set names no
    /// stored document of a declared kind: nothing is written, in the transaction of the caller too.
    /// </exception>
    public async Task WriteAsync<T>(RegisterSet<T> set, CancellationToken cancellationToken = default)
        where T : InformationRecord
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var register = _store.Model.Get(typeof(T));
        await PrepareSetAsync(register, set, cancellationToken);
        await RunInTransactionAsync(token => WriteCoreAsync(register, set, token), cancellationToken);
    }

    /// <summary>
    /// Checks that a set can be written and fills the standard fields of its records, before
    /// anything is written: the recorder, the periods and the dimensions, then the rounding of the
    /// periods. A posting of a document prepares every one of its sets this way before it writes
    /// the document, so that a refusal of a set leaves the registers as they were.
    /// </summary>
    private async Task PrepareSetAsync<T>(RegisterDefinition register, RegisterSet<T> set, CancellationToken cancellationToken)
        where T : InformationRecord
    {
        Check(register, set);
        RequireTransaction();

        // The rules of the zone are read once every refusal is made, as each of them leaves the database untouched, and only
        // where a period is rounded: the records of an accumulation register take the period of the set, a periodic register
        // rounds the period of every record, and the totals are corrected from those periods.
        if (register.HasTotals)
        {
            RequireReadCommitted(register);
        }

        if (register.IsPeriodic || register.AccumulationKind is not null)
        {
            await RequireTimeZoneAsync(cancellationToken);
        }

        Round(register, set, () => _store.Zone);
    }

    /// <summary>
    /// Prepares a set for a posting, and reads what a write refuses the set for before anything
    /// is written: its references, where the store checks them. The recorder of the set is the
    /// document of the posting, which the posting writes itself and whose document kind the
    /// register declares, so it is not looked for. The write of the prepared set follows,
    /// inside the transaction of the posting.
    /// </summary>
    internal async Task PrepareSetForPostingAsync<T>(RegisterSet<T> set, CancellationToken cancellationToken)
        where T : InformationRecord
    {
        var register = _store.Model.Get(typeof(T));
        await PrepareSetAsync(register, set, cancellationToken);
        await RequireStoredReferencesAsync(register, set, cancellationToken);
    }

    /// <summary>
    /// Writes a set prepared by <see cref="PrepareSetForPostingAsync{T}"/>, without reading its
    /// references again: in the transaction of the session or of the caller. A posting writes its
    /// sets this way after the document, and takes the movements of a document from a register by
    /// an empty set written this way.
    /// </summary>
    internal async Task WritePreparedAsync<T>(RegisterSet<T> set, CancellationToken cancellationToken)
        where T : InformationRecord
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var register = _store.Model.Get(typeof(T));
        await RunInTransactionAsync(token => WritePreparedCoreAsync(register, set, token), cancellationToken);
    }

    /// <summary>
    /// Builds the totals of a register that keeps them, from its movements: the balance of every
    /// combination of dimensions at the start of every interval from <paramref name="from"/>, or
    /// from the beginning, to the interval after the current one. Run it once when a register
    /// gets its totals, and when its movements were changed without the library: a write keeps
    /// the totals correct, but cannot rebuild them. The writes of the register wait until it ends.
    /// In a store that keeps tenants, the totals are those of the tenant of the transaction, and
    /// the writes of the register wait in every tenant.
    /// </summary>
    /// <typeparam name="T">Record class of the register.</typeparam>
    /// <param name="from">Start of the first interval to build; the totals of the earlier intervals stay.</param>
    /// <param name="cancellationToken">Cancels the recalculation.</param>
    /// <exception cref="InvalidOperationException">The register keeps no totals.</exception>
    public async Task RecalculateTotalsAsync<T>(DateTimeOffset? from = null, CancellationToken cancellationToken = default)
        where T : AccumulationRecord
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var register = _store.Model.Get(typeof(T), RegisterKind.Accumulation);
        if (!register.HasTotals)
        {
            throw new InvalidOperationException(
                $"The register '{register.Name}' keeps no totals: give it TotalsPeriodicity in its attribute to make it keep them.");
        }

        RequireTransaction();
        RequireReadCommitted(register);
        await RequireTimeZoneAsync(cancellationToken);
        await RunInTransactionAsync(async token =>
        {
            await ExecuteAsync(_store.Sql.LockTotals(register), token);
            var periodicity = register.TotalsPeriodicity!.Value;
            var start = from is null ? DateTimeOffset.MinValue : RegisterPeriod.Normalize(periodicity, from.Value, _store.Zone);
            await BuildTotalsAsync(register, start, token);
        }, cancellationToken);
    }

    /// <summary>The stored records of a register that match a condition, as they were written.</summary>
    public Task<IReadOnlyList<T>> RecordsAsync<T>(
        Expression<Func<T, bool>>? condition = null,
        CancellationToken cancellationToken = default)
        where T : InformationRecord =>
        QueryAsync<T>(_store.Sql.Records(condition), cancellationToken);

    /// <summary>
    /// The slice of the last records of an information register: for every combination of
    /// dimensions the record with the greatest period that is not after the moment.
    /// </summary>
    public Task<IReadOnlyList<T>> SliceLastAsync<T>(
        RegisterMoment moment,
        Expression<Func<T, bool>>? condition = null,
        CancellationToken cancellationToken = default)
        where T : InformationRecord =>
        QueryAsync<T>(_store.Sql.SliceLast(moment, condition), cancellationToken);

    /// <summary>
    /// The slice of the first records of an information register: for every combination of
    /// dimensions the record with the least period that is not before the moment.
    /// </summary>
    public Task<IReadOnlyList<T>> SliceFirstAsync<T>(
        RegisterMoment moment,
        Expression<Func<T, bool>>? condition = null,
        CancellationToken cancellationToken = default)
        where T : InformationRecord =>
        QueryAsync<T>(_store.Sql.SliceFirst(moment, condition), cancellationToken);

    /// <summary>
    /// The balances of a balance register: for every combination of the dimensions of its
    /// grouping, all of them by default, the resources carry the sum of the incomes minus the
    /// expenses with a period not after the moment. When the register keeps totals and the
    /// condition is over the dimensions alone, the balance is read from the totals of the interval
    /// of the moment. A grouping names the dimensions the rows are grouped by, like
    /// <c>x => x.Warehouse</c> or <c>x => new { x.Warehouse, x.Kind }</c>: the other dimensions of
    /// a row keep their default values. A condition over the columns leaves out the rows that do
    /// not match it, like <c>x => x.Quantity > 0</c>. The rules of the time zone of the store are
    /// read from PostgreSQL first when the register keeps totals and no session did: the totals
    /// start where the rounding says.
    /// </summary>
    public async Task<IReadOnlyList<T>> BalanceAsync<T>(
        RegisterMoment moment,
        Expression<Func<T, bool>>? condition = null,
        Expression<Func<T, object?>>? grouping = null,
        Expression<Func<T, bool>>? having = null,
        CancellationToken cancellationToken = default)
        where T : AccumulationRecord
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        RequireTransaction();

        // The rules of the zone are read for a register which keeps totals: the balance at the start of an interval is
        // read from them, and they start where the rounding says. A register which keeps none sums its movements, and
        // is not charged for the read.
        if (_store.Model.Get(typeof(T)).HasTotals)
        {
            await RequireTimeZoneAsync(cancellationToken);
        }

        return await QueryAsync<T>(_store.Sql.Balance<T>(moment, condition, grouping, having), cancellationToken);
    }

    /// <summary>
    /// The turnovers of an accumulation register for a period: a row per combination of the
    /// dimensions of its grouping, all of them by default, or per recorder or per interval inside
    /// it. A grouping names the dimensions the rows are grouped by, like <c>x => x.Warehouse</c>
    /// or <c>x => new { x.Warehouse, x.Kind }</c>. A condition over the columns leaves out the
    /// rows that do not match it, like <c>row => row.QuantityIncome > 0</c>.
    /// </summary>
    /// <typeparam name="T">Record class of the register.</typeparam>
    /// <typeparam name="TRow">
    /// Class of the rows. Its properties are filled from the columns by name: the dimensions,
    /// <c>Period</c> and <c>Recorder</c> when the rows are split, then per resource
    /// <c>&lt;Resource&gt;Income</c> and <c>&lt;Resource&gt;Expense</c> for a balance register
    /// or <c>&lt;Resource&gt;Turnover</c> for a turnover register. A property of it names a
    /// column in a condition over the columns too.
    /// </typeparam>
    public Task<IReadOnlyList<TRow>> TurnoversAsync<T, TRow>(
        DateTimeOffset begin,
        DateTimeOffset end,
        TurnoverPeriodicity periodicity = TurnoverPeriodicity.None,
        Expression<Func<T, bool>>? condition = null,
        Expression<Func<T, object?>>? grouping = null,
        Expression<Func<TRow, bool>>? having = null,
        CancellationToken cancellationToken = default)
        where T : AccumulationRecord =>
        QueryAsync<TRow>(_store.Sql.Turnovers<T, TRow>(begin, end, periodicity, condition, grouping, having), cancellationToken);

    /// <summary>
    /// The balances and the turnovers of a balance register for a period: for every combination
    /// of the dimensions of its grouping, all of them by default, the balance at the start of
    /// every row, its income, expense, turnover and the balance at its end. When the register
    /// keeps totals and the condition is over the dimensions alone, the balance at the start is
    /// read from them. A grouping names the dimensions the rows are grouped by, like
    /// <c>x => x.Warehouse</c>. A condition over the columns leaves out the rows that do not
    /// match it, like <c>row => row.QuantityTurnover &lt; 0</c>. The rules of the time zone of
    /// the store are read from PostgreSQL first when the rows are split by intervals or the
    /// register keeps totals, and no session did: the intervals are cut where the rounding says,
    /// and the totals, which the balance at the start of the period is read from, start there.
    /// </summary>
    /// <typeparam name="T">Record class of the register.</typeparam>
    /// <typeparam name="TRow">
    /// Class of the rows. Its properties are filled from the columns by name: the dimensions,
    /// <c>Period</c> and <c>Recorder</c> when the rows are split, then per resource
    /// <c>&lt;Resource&gt;BalanceBegin</c>, <c>&lt;Resource&gt;Income</c>,
    /// <c>&lt;Resource&gt;Expense</c>, <c>&lt;Resource&gt;Turnover</c> and
    /// <c>&lt;Resource&gt;BalanceEnd</c>. A property of it names a column in a condition over
    /// the columns too.
    /// </typeparam>
    public async Task<IReadOnlyList<TRow>> BalanceAndTurnoversAsync<T, TRow>(
        DateTimeOffset begin,
        DateTimeOffset end,
        TurnoverPeriodicity periodicity = TurnoverPeriodicity.None,
        Expression<Func<T, bool>>? condition = null,
        Expression<Func<T, object?>>? grouping = null,
        Expression<Func<TRow, bool>>? having = null,
        CancellationToken cancellationToken = default)
        where T : AccumulationRecord
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        RequireTransaction();

        // The rules of the zone are read where a moment is rounded: the intervals are cut where the rounding says, and
        // so start the totals the balance at the start of the period is read from. The rows of the whole period of a
        // register which keeps no totals round nothing, and are not charged for the read.
        if (periodicity != TurnoverPeriodicity.None || _store.Model.Get(typeof(T)).HasTotals)
        {
            await RequireTimeZoneAsync(cancellationToken);
        }

        return await QueryAsync<TRow>(_store.Sql.BalanceAndTurnovers<T, TRow>(begin, end, periodicity, condition, grouping, having), cancellationToken);
    }

    /// <summary>
    /// The rules of the time zone of the store, read before a period is rounded: the store reads
    /// them once, here on the connection of the session when no session did.
    /// </summary>
    private Task<RegisterZone> RequireTimeZoneAsync(CancellationToken cancellationToken) =>
        _store.RequireTimeZoneAsync(Connection, Transaction, cancellationToken);

    /// <summary>Fills the standard fields of the records of a set and checks that the set can be written.</summary>
    internal void Prepare<T>(RegisterDefinition register, RegisterSet<T> set)
        where T : InformationRecord
    {
        Check(register, set);
        Round(register, set, () => _store.Zone);
    }

    /// <summary>
    /// Checks that a set can be written where no period is rounded, in the order recorder,
    /// periods, dimensions: a write refuses the set here before the database is touched, and
    /// reads the rules of the zone of the store after it alone.
    /// </summary>
    private static void Check<T>(RegisterDefinition register, RegisterSet<T> set)
        where T : InformationRecord
    {
        if (register.HasRecorder)
        {
            if (set.Recorder is null)
            {
                throw new InvalidOperationException($"The register '{register.Name}' is subordinate to a recorder: set Recorder of the set.");
            }

            RequirePeriods(register, set);
            if (register.HasTotals)
            {
                RequireDimensions(register, set.Records, "keeps totals");
            }

            return;
        }

        if (set.Recorder is not null)
        {
            throw new InvalidOperationException($"The register '{register.Name}' has independent write mode: its records have no recorder.");
        }

        RequirePeriods(register, set);
        RequireDimensions(register, set.Records, "has independent write mode");
    }

    /// <summary>
    /// Fills the standard fields of the records of a set, rounds their periods, and refuses two
    /// records with one key. The rules of the zone come from the delegate, which the rounding
    /// asks alone where a period is rounded.
    /// </summary>
    private static void Round<T>(RegisterDefinition register, RegisterSet<T> set, Func<RegisterZone> zone)
        where T : InformationRecord
    {
        var records = set.Records;
        if (register.HasRecorder)
        {
            var recorder = set.Recorder!.Value;
            var period = register.AccumulationKind is null
                ? (DateTimeOffset?)null
                : RegisterPeriod.Normalize(RegisterPeriodicity.Second, set.Period, zone());
            for (var index = 0; index < records.Count; index++)
            {
                var record = records[index];
                record.Recorder = recorder;
                record.LineNumber = index + 1;
                if (period is not null)
                {
                    record.Period = period.Value;
                }
                else if (register.IsPeriodic)
                {
                    record.Period = RegisterPeriod.Normalize(register.Periodicity, record.Period, zone());
                }
            }

            return;
        }

        // A double key would reach the primary key of the table in the middle of the write: the set is checked
        // first, whatever the periodicity.
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var record in records)
        {
            if (register.IsPeriodic)
            {
                record.Period = RegisterPeriod.Normalize(register.Periodicity, record.Period, zone());
                record.Recorder = null;
                record.LineNumber = 0;
            }

            if (!keys.Add(Key(register, record)))
            {
                throw new InvalidOperationException(register.IsPeriodic
                    ? $"The set has more than one record with the period {record.Period:O} and the same dimensions: one key, one record."
                    : "The set has more than one record with the same dimensions: one key, one record.");
            }
        }
    }

    /// <summary>
    /// The periods the records are written with are required before the database is touched, as a
    /// null in a dimension is. A period left out is the default of DateTimeOffset, the first day of
    /// year 1, and a record written with it would count in every slice and every balance read after
    /// that year. An empty set writes no record and needs none.
    /// </summary>
    private static void RequirePeriods<T>(RegisterDefinition register, RegisterSet<T> set)
        where T : InformationRecord
    {
        if (register.AccumulationKind is not null)
        {
            if (set.Records.Count > 0 && set.Period == default)
            {
                throw new InvalidOperationException(
                    $"The register '{register.Name}' takes one period for all its records from the set: set Period of the set.");
            }

            return;
        }

        // The period of the set is the one an accumulation register takes: no record of an information register would be written with it.
        if (set.Period != default)
        {
            throw new InvalidOperationException(
                $"The register '{register.Name}' is an information register: every record has its own period, and the Period of the set is not looked at.");
        }

        if (!register.IsPeriodic)
        {
            return;
        }

        for (var index = 0; index < set.Records.Count; index++)
        {
            if (set.Records[index].Period == default)
            {
                throw new InvalidOperationException(
                    $"The register '{register.Name}' is periodic, and record {index + 1} of the set has no period: set Period of the record.");
            }
        }
    }

    /// <summary>
    /// A null in a dimension of a record is refused before the database is touched: the dimensions
    /// of a register with independent write mode are its key columns, and a register that keeps
    /// totals has no row of totals for a combination with a NULL dimension.
    /// </summary>
    private static void RequireDimensions(RegisterDefinition register, IReadOnlyList<InformationRecord> records, string why)
    {
        for (var index = 0; index < records.Count; index++)
        {
            foreach (var field in register.Dimensions)
            {
                if (field.Property.GetValue(records[index]) is null)
                {
                    throw new InvalidOperationException(
                        $"The register '{register.Name}' {why}, and a dimension of its records cannot be null: "
                        + $"'{field.PropertyName}' of record {index + 1} is.");
                }
            }
        }
    }

    private async Task WriteCoreAsync<T>(RegisterDefinition register, RegisterSet<T> set, CancellationToken cancellationToken)
        where T : InformationRecord
    {
        await RequireStoredRecorderAsync(register, set.Recorder, cancellationToken);
        await RequireStoredReferencesAsync(register, set, cancellationToken);
        await WritePreparedCoreAsync(register, set, cancellationToken);
    }

    /// <summary>Writes the movements of a set whose recorder and references were read, or which a posting vouches for.</summary>
    private async Task WritePreparedCoreAsync<T>(RegisterDefinition register, RegisterSet<T> set, CancellationToken cancellationToken)
        where T : InformationRecord
    {
        if (register.HasTotals)
        {
            await WriteWithTotalsAsync(register, set, cancellationToken);
            return;
        }

        await WriteMovementsAsync(register, set, cancellationToken);
    }

    /// <summary>
    /// In a store that checks references, reads that the recorder of a set names a stored
    /// document of one of the document kinds the register declares, where it declares them. A
    /// register which declares none takes any id. The read comes first, as nothing is written
    /// while it fails.
    /// </summary>
    /// <exception cref="InvalidOperationException">The recorder of the set names no stored document of a declared kind. Nothing is written.</exception>
    private async Task RequireStoredRecorderAsync(RegisterDefinition register, Guid? recorder, CancellationToken cancellationToken)
    {
        // The movements of a set belong to a document which is stored, where the register says which kinds may write it.
        if (!_store.ChecksReferences || register.Recorders.Count == 0 || recorder is not { } id)
        {
            return;
        }

        if (await ExecuteScalarAsync(_store.Sql.RecorderIsStored(register, id), cancellationToken) is not true)
        {
            throw new InvalidOperationException(RecorderNotStored(register, id));
        }
    }

    /// <summary>
    /// In a store that checks references, reads before anything is written that every reference of
    /// the set names a stored element of its catalog or a stored document of its document kind.
    /// The read comes first: a write is several statements, and a refusal after the first of them
    /// would leave a register without the records the write replaces, and the totals of a register
    /// that keeps them wrong.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// A reference of a record names no stored element or document. Nothing is written, in the transaction of the caller too.
    /// </exception>
    private async Task RequireStoredReferencesAsync<T>(RegisterDefinition register, RegisterSet<T> set, CancellationToken cancellationToken)
        where T : InformationRecord
    {
        if (!_store.ChecksReferences)
        {
            return;
        }

        foreach (var field in register.Fields.Where(field => field.Reference is not null))
        {
            var ids = new HashSet<Guid>();
            foreach (var record in set.Records)
            {
                // NULL and the empty reference name no element: nothing is looked for behind them.
                if (ReferenceType.IdOf(field.Property.GetValue(record)) is { } id && id != Guid.Empty)
                {
                    ids.Add(id);
                }
            }

            if (ids.Count == 0)
            {
                continue;
            }

            var missing = await ReadIdsAsync(_store.Sql.MissingReferences(field, [.. ids]), cancellationToken);
            if (missing.Count > 0)
            {
                throw new InvalidOperationException(ReferencesNotStored(register, field, [.. missing]));
            }
        }
    }

    // How many elements a sentence names that name no stored one: the rest are the same refusal over again.
    private const int IdsInASentence = 10;

    private string ReferencesNotStored(RegisterDefinition register, RegisterField field, IReadOnlyList<Guid> missing)
    {
        var target = _store.Model.ReferenceTarget(field.Reference!);
        var role = field.Kind.ToString().ToLowerInvariant();
        var named = missing.Order().ToList();
        var head = $"Nothing was written to the register '{register.Name}': the {role} '{field.PropertyName}' of its records names ";
        return named.Count == 1
            ? head + $"the {target.Noun} '{named[0]}' of the {target.TypeName} '{target.Name}', which is not stored."
            : head + $"{named.Count} {target.Noun}s of the {target.TypeName} '{target.Name}' which are not stored: "
                + string.Join(", ", named.Take(IdsInASentence).Select(id => $"'{id}'"))
                + (named.Count > IdsInASentence ? $" and {named.Count - IdsInASentence} more." : ".");
    }

    private static string RecorderNotStored(RegisterDefinition register, Guid recorder)
    {
        var kinds = register.Recorders.Select(kind => $"'{kind.Name}'").ToList();
        return $"Nothing was written to the register '{register.Name}': the recorder '{recorder}' of its set names no stored document "
            + (kinds.Count == 1
                ? $"of the document kind {kinds[0]}."
                : $"of the document kinds {string.Join(", ", kinds)}.");
    }

    /// <summary>Writes the movements of a set: the records of its recorder or of its filter go, then the records of the set come.</summary>
    private async Task WriteMovementsAsync<T>(RegisterDefinition register, RegisterSet<T> set, CancellationToken cancellationToken)
        where T : InformationRecord
    {
        if (register.HasRecorder)
        {
            await ExecuteAsync(_store.Sql.DeleteByRecorder(register, set.Recorder!.Value), cancellationToken);
        }
        else if (set.Filter is not null)
        {
            await ExecuteAsync(_store.Sql.DeleteByCondition(register, set.Filter), cancellationToken);
        }

        if (set.Records.Count > 0)
        {
            await ExecuteAsync(_store.Sql.Insert(register, set.Records, overwrite: !register.HasRecorder && set.Filter is null), cancellationToken);
        }
    }

    /// <summary>
    /// Writes the set of a register that keeps totals. The totals table is locked before it is
    /// read, so that a write never meets the opening of an interval halfway; the movements are
    /// written as for every register; then the totals are corrected by what the write changed.
    /// A register without any interval of totals gets them built by its first write.
    /// </summary>
    private async Task WriteWithTotalsAsync<T>(RegisterDefinition register, RegisterSet<T> set, CancellationToken cancellationToken)
        where T : InformationRecord
    {
        RequireReadCommitted(register);

        // Building the totals reads every movement, which wants the table to itself; a write that only corrects them lets other writes go on.
        var build = await TotalsHorizonAsync(register, cancellationToken) is null;
        await ExecuteAsync(build ? _store.Sql.LockTotals(register) : _store.Sql.LockTotalsForWrite(register), cancellationToken);
        var horizon = await TotalsHorizonAsync(register, cancellationToken);
        var hadMovements = false;
        IReadOnlyList<T> stored = [];
        if (horizon is null)
        {
            // Until an interval of totals exists there is nothing to correct. A register that never had
            // movements gets its totals from its first write; any other waits for a recalculation.
            hadMovements = await HasMovementsAsync(register, cancellationToken);
        }
        else
        {
            horizon = await OpenTotalsAsync(register, horizon.Value, cancellationToken);
            var recorder = set.Recorder!.Value;
            stored = await RecordsAsync<T>(x => x.Recorder == recorder, cancellationToken);
        }

        await WriteMovementsAsync(register, set, cancellationToken);

        if (horizon is not null)
        {
            var rows = TotalsDiff.Rows(register, _store.Zone, stored, set.Records, horizon.Value);

            // PostgreSQL takes 65535 parameters in a statement, and a write dated far back has a row per interval.
            foreach (var batch in rows.Chunk(TotalsRowsInAStatement))
            {
                await ExecuteAsync(_store.Sql.InsertTotals(register, batch), cancellationToken);
                await ExecuteAsync(_store.Sql.DeleteZeroTotals(register, batch, horizon.Value), cancellationToken);
            }
        }
        else if (build && !hadMovements)
        {
            await BuildTotalsAsync(register, DateTimeOffset.MinValue, cancellationToken);
        }
    }

    /// <summary>Builds the totals of a register from the start of an interval on: what is there goes first.</summary>
    private async Task BuildTotalsAsync(RegisterDefinition register, DateTimeOffset from, CancellationToken cancellationToken)
    {
        await ExecuteAsync(_store.Sql.DeleteTotals(register, from), cancellationToken);
        await ExecuteAsync(_store.Sql.BuildTotals(register, from, AfterCurrentInterval(register)), cancellationToken);
    }

    /// <summary>
    /// Runs an action in the transaction of the session or, without one, in a transaction of its
    /// own that it commits; when that one fails, it is rolled back and the failure is thrown. A
    /// store that keeps tenants has no transaction of its own to run in: the session needs one.
    /// </summary>
    /// <exception cref="InvalidOperationException">The store keeps tenants and the session has no transaction.</exception>
    private async Task RunInTransactionAsync(Func<CancellationToken, Task> action, CancellationToken cancellationToken)
    {
        RequireTransaction();
        if (Transaction is not null)
        {
            await action(cancellationToken);
            return;
        }

        await BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken);
        try
        {
            await action(cancellationToken);
            await CommitAsync(cancellationToken);
        }
        catch
        {
            // The failure that brought us here matters more than one that could happen while rolling back.
            try
            {
                await RollbackAsync();
            }
            catch (Exception exception) when (exception is NpgsqlException or InvalidOperationException)
            {
                // The connection disposes with the session and rolls the transaction back itself.
            }

            throw;
        }
    }

    /// <summary>
    /// The totals are corrected from what a write reads of them. Under Repeatable Read a write
    /// would not see an interval opened while it ran, so a register that keeps totals is written
    /// and recalculated in Read Committed alone.
    /// </summary>
    private void RequireReadCommitted(RegisterDefinition register)
    {
        if (Transaction is { IsolationLevel: not (IsolationLevel.ReadCommitted or IsolationLevel.ReadUncommitted) })
        {
            throw new InvalidOperationException(
                $"The register '{register.Name}' keeps totals, which a write corrects from what it reads: "
                + "write it and recalculate it in a transaction of the isolation level ReadCommitted.");
        }
    }

    /// <summary>The horizon of the totals of a register: the latest start of an interval they cover, or null when there are none.</summary>
    private async Task<DateTimeOffset?> TotalsHorizonAsync(RegisterDefinition register, CancellationToken cancellationToken)
    {
        await using var command = _store.Sql.TotalsHorizon(register).ToCommand(Connection, Transaction);
        var value = await command.ExecuteScalarAsync(cancellationToken);
        // Npgsql answers a timestamptz as a DateTime in UTC, or as a DateTimeOffset when the data source is set to.
        return value switch
        {
            null or DBNull => null,
            DateTime time => new DateTimeOffset(DateTime.SpecifyKind(time, DateTimeKind.Utc)),
            DateTimeOffset moment => moment,
            _ => throw new NotSupportedException($"The horizon of the totals of '{register.Name}' came as '{value.GetType().Name}'."),
        };
    }

    private async Task<bool> HasMovementsAsync(RegisterDefinition register, CancellationToken cancellationToken)
    {
        await using var command = _store.Sql.HasMovements(register).ToCommand(Connection, Transaction);
        return (bool)(await command.ExecuteScalarAsync(cancellationToken))!;
    }

    /// <summary>
    /// Opens the intervals of the totals of a register up to the one after the current: the first
    /// write after the start of an interval brings every combination over to it.
    /// </summary>
    private async Task<DateTimeOffset> OpenTotalsAsync(RegisterDefinition register, DateTimeOffset horizon, CancellationToken cancellationToken)
    {
        var target = AfterCurrentInterval(register);
        while (horizon < target)
        {
            // The totals go as far as the clock does: no interval follows its last one.
            if (RegisterPeriod.Next(register.TotalsPeriodicity!.Value, horizon, _store.Zone) is not { } next)
            {
                break;
            }

            await ExecuteAsync(_store.Sql.OpenTotals(register, horizon, next), cancellationToken);
            horizon = next;
        }

        return horizon;
    }

    /// <summary>
    /// The start of the interval that follows the current one: the horizon the totals are kept to.
    /// The last moment of the clock when no interval follows the current one.
    /// </summary>
    private DateTimeOffset AfterCurrentInterval(RegisterDefinition register)
    {
        var periodicity = register.TotalsPeriodicity!.Value;
        return RegisterPeriod.Next(periodicity, RegisterPeriod.Normalize(periodicity, DateTimeOffset.UtcNow, _store.Zone), _store.Zone)
            ?? DateTimeOffset.MaxValue;
    }

    private async Task ExecuteAsync(SqlStatement statement, CancellationToken cancellationToken)
    {
        await using var command = statement.ToCommand(Connection, Transaction);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    /// <summary>
    /// The key of a record of a register with independent write mode: its period and its dimensions.
    /// Without a periodicity the table has no period column, and the period of a record is no part of its key.
    /// The dimensions are not null: <see cref="RequireDimensions"/> ran over the set.
    /// </summary>
    private static string Key(RegisterDefinition register, InformationRecord record)
    {
        var parts = new string[register.Dimensions.Count + 1];
        parts[0] = register.IsPeriodic ? record.Period.UtcTicks.ToString(CultureInfo.InvariantCulture) : string.Empty;
        for (var index = 0; index < register.Dimensions.Count; index++)
        {
            var value = register.Dimensions[index].Property.GetValue(record)!;
            var text = value.GetType().Name + ":" + Convert.ToString(value, CultureInfo.InvariantCulture);
            // The length ends a part where it says, whatever a text dimension holds: two keys that read alike are two keys.
            parts[index + 1] = text.Length + ":" + text;
        }

        return string.Join("\u001f", parts);
    }
}
