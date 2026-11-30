using System.Data;
using System.Globalization;
using System.Linq.Expressions;
using Npgsql;
using Infobase.Metadata;

namespace Infobase;

/// <summary>
/// One connection to a store through which record sets are written and virtual tables are read.
/// A write runs in the transaction of the session; without one, every write opens and commits
/// its own.
/// </summary>
public sealed class InfobaseSession : IAsyncDisposable
{
    private readonly InfobaseStore _store;
    private bool _disposed;

    internal InfobaseSession(NpgsqlConnection connection, InfobaseStore store)
    {
        Connection = connection;
        _store = store;
    }

    /// <summary>The connection of the session. The application may use it for its own commands.</summary>
    public NpgsqlConnection Connection { get; }

    /// <summary>The transaction of the session, when one is open.</summary>
    public NpgsqlTransaction? Transaction { get; private set; }

    /// <summary>Opens a transaction for the next writes; the application commits it itself.</summary>
    public async Task BeginTransactionAsync(
        IsolationLevel isolationLevel = IsolationLevel.ReadCommitted,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (Transaction is not null)
        {
            throw new InvalidOperationException("The session already has a transaction.");
        }

        Transaction = await Connection.BeginTransactionAsync(isolationLevel, cancellationToken);
    }

    /// <summary>Commits the transaction of the session.</summary>
    public async Task CommitAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var transaction = Transaction ?? throw new InvalidOperationException("The session has no transaction to commit.");
        await transaction.CommitAsync(cancellationToken);
        Transaction = null;
    }

    /// <summary>Rolls the transaction of the session back. Does nothing when there is none.</summary>
    public async Task RollbackAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var transaction = Transaction;
        if (transaction is null)
        {
            return;
        }

        await transaction.RollbackAsync(cancellationToken);
        Transaction = null;
    }

    /// <summary>
    /// Writes a set of records. A register subordinate to a recorder loses the records of that
    /// recorder first; a register with independent write mode replaces the stored records with
    /// the keys of the written ones, and those matching the filter of the set.
    /// </summary>
    public async Task WriteAsync<T>(RegisterSet<T> set, CancellationToken cancellationToken = default)
        where T : InformationRecord
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var register = _store.Model.Get(typeof(T));
        Prepare(register, set);

        if (Transaction is not null)
        {
            await WriteCoreAsync(register, set, cancellationToken);
            return;
        }

        await BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken);
        try
        {
            await WriteCoreAsync(register, set, cancellationToken);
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
    /// The balances of a balance register: for every combination of dimensions the resources
    /// carry the sum of the incomes minus the expenses with a period not after the moment.
    /// </summary>
    public Task<IReadOnlyList<T>> BalanceAsync<T>(
        RegisterMoment moment,
        Expression<Func<T, bool>>? condition = null,
        CancellationToken cancellationToken = default)
        where T : AccumulationRecord =>
        QueryAsync<T>(_store.Sql.Balance(moment, condition), cancellationToken);

    /// <summary>
    /// The turnovers of an accumulation register for a period: a row per combination of
    /// dimensions, or per recorder or per interval inside it.
    /// </summary>
    /// <typeparam name="T">Record class of the register.</typeparam>
    /// <typeparam name="TRow">
    /// Class of the rows. Its properties are filled from the columns by name: the dimensions,
    /// <c>Period</c> and <c>Recorder</c> when the rows are split, then per resource
    /// <c>&lt;Resource&gt;Income</c> and <c>&lt;Resource&gt;Expense</c> for a balance register
    /// or <c>&lt;Resource&gt;Turnover</c> for a turnover register.
    /// </typeparam>
    public Task<IReadOnlyList<TRow>> TurnoversAsync<T, TRow>(
        DateTimeOffset begin,
        DateTimeOffset end,
        TurnoverPeriodicity periodicity = TurnoverPeriodicity.None,
        Expression<Func<T, bool>>? condition = null,
        CancellationToken cancellationToken = default)
        where T : AccumulationRecord =>
        QueryAsync<TRow>(_store.Sql.Turnovers(begin, end, periodicity, condition), cancellationToken);

    /// <summary>
    /// The balances and the turnovers of a balance register for a period: the balance at the
    /// start of every row, its income, expense, turnover and the balance at its end.
    /// </summary>
    /// <typeparam name="T">Record class of the register.</typeparam>
    /// <typeparam name="TRow">
    /// Class of the rows. Its properties are filled from the columns by name: the dimensions,
    /// <c>Period</c> and <c>Recorder</c> when the rows are split, then per resource
    /// <c>&lt;Resource&gt;BalanceBegin</c>, <c>&lt;Resource&gt;Income</c>,
    /// <c>&lt;Resource&gt;Expense</c>, <c>&lt;Resource&gt;Turnover</c> and
    /// <c>&lt;Resource&gt;BalanceEnd</c>.
    /// </typeparam>
    public Task<IReadOnlyList<TRow>> BalanceAndTurnoversAsync<T, TRow>(
        DateTimeOffset begin,
        DateTimeOffset end,
        TurnoverPeriodicity periodicity = TurnoverPeriodicity.None,
        Expression<Func<T, bool>>? condition = null,
        CancellationToken cancellationToken = default)
        where T : AccumulationRecord =>
        QueryAsync<TRow>(_store.Sql.BalanceAndTurnovers(begin, end, periodicity, condition), cancellationToken);

    /// <summary>Runs a statement of the store and reads its rows into objects by column name.</summary>
    public async Task<IReadOnlyList<TRow>> QueryAsync<TRow>(SqlStatement statement, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        await using var command = statement.ToCommand(Connection, Transaction);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await Materializer.ReadAsync<TRow>(reader, cancellationToken);
    }

    /// <summary>Closes the connection of the session. A transaction that is still open rolls back.</summary>
    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        // A transaction that is still open rolls back with the connection.
        Transaction = null;
        await Connection.DisposeAsync();
    }

    /// <summary>Fills the standard fields of the records of a set and checks that the set can be written.</summary>
    internal void Prepare<T>(RegisterDefinition register, RegisterSet<T> set)
        where T : InformationRecord
    {
        var records = set.Records;
        if (register.HasRecorder)
        {
            var recorder = set.Recorder
                ?? throw new InvalidOperationException($"The register '{register.Name}' is subordinate to a recorder: set Recorder of the set.");
            var period = register.AccumulationKind is null
                ? (DateTimeOffset?)null
                : RegisterPeriod.Normalize(RegisterPeriodicity.Second, set.Period, _store.TimeZone);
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
                    record.Period = RegisterPeriod.Normalize(register.Periodicity, record.Period, _store.TimeZone);
                }
            }

            return;
        }

        if (set.Recorder is not null)
        {
            throw new InvalidOperationException($"The register '{register.Name}' has independent write mode: its records have no recorder.");
        }

        if (register.IsPeriodic)
        {
            var keys = new HashSet<string>(StringComparer.Ordinal);
            foreach (var record in records)
            {
                record.Period = RegisterPeriod.Normalize(register.Periodicity, record.Period, _store.TimeZone);
                record.Recorder = null;
                record.LineNumber = 0;
                if (!keys.Add(Key(register, record)))
                {
                    throw new InvalidOperationException(
                        $"The set has more than one record with the period {record.Period:O} and the same dimensions: one key, one record.");
                }
            }
        }
    }

    private async Task WriteCoreAsync<T>(RegisterDefinition register, RegisterSet<T> set, CancellationToken cancellationToken)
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

    private async Task ExecuteAsync(SqlStatement statement, CancellationToken cancellationToken)
    {
        await using var command = statement.ToCommand(Connection, Transaction);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    /// <summary>The key of a record of a register with independent write mode: its period and its dimensions.</summary>
    private static string Key(RegisterDefinition register, InformationRecord record)
    {
        var parts = new string[register.Dimensions.Count + 1];
        parts[0] = record.Period.UtcTicks.ToString(CultureInfo.InvariantCulture);
        for (var index = 0; index < register.Dimensions.Count; index++)
        {
            var value = register.Dimensions[index].Property.GetValue(record);
            parts[index + 1] = value is null
                ? "\0"
                : value.GetType().Name + ":" + Convert.ToString(value, CultureInfo.InvariantCulture);
        }

        return string.Join("\u001f", parts);
    }
}
