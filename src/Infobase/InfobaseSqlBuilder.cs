using System.Globalization;
using System.Linq.Expressions;
using Infobase.Metadata;

namespace Infobase;

/// <summary>
/// SQL of the registers of a store: their tables, their record sets and their virtual tables.
/// The statements are public, so an application can run them its own way (Dapper, EF Core).
/// </summary>
public sealed class InfobaseSqlBuilder
{
    private readonly InfobaseModel _model;
    private readonly TimeZoneInfo _timeZone;
    private readonly string _timeZoneId;

    internal InfobaseSqlBuilder(InfobaseModel model, TimeZoneInfo timeZone)
    {
        _model = model;
        _timeZone = timeZone;
        _timeZoneId = ToIanaId(timeZone);
    }

    /// <summary>Creates the schema <c>reg</c> and the table and the index of every register. Safe to run again.</summary>
    public string CreateScript()
    {
        var sql = new SqlText();
        sql.AppendLine("CREATE SCHEMA IF NOT EXISTS \"reg\";");
        foreach (var register in _model.Registers)
        {
            sql.AppendLine(CreateTable(register));
            // Without a period the primary key already covers the dimensions.
            if (register.IsPeriodic && register.Dimensions.Count > 0)
            {
                sql.AppendLine(CreateIndex(register));
            }
        }

        return sql.Build().Text;
    }

    /// <summary>
    /// The stored records of a register, by period, recorder, line and dimensions; only those
    /// that match the condition, when there is one.
    /// </summary>
    public SqlStatement Records<T>(Expression<Func<T, bool>>? condition = null)
        where T : InformationRecord
    {
        var register = _model.Get(typeof(T));
        var order = new List<string>();
        if (register.IsPeriodic)
        {
            order.Add("\"period\"");
        }

        if (register.HasRecorder)
        {
            order.AddRange(["\"recorder\"", "\"line_number\""]);
        }

        order.AddRange(register.Dimensions.Select(field => field.QuotedColumnName));

        var sql = new SqlText();
        sql.Append("SELECT ").Append(QuoteColumns(ColumnNames(register))).Append($"\nFROM {register.QuotedTableName}");
        if (condition is not null)
        {
            sql.Append("\nWHERE ");
            FilterTranslator.Append(sql, register, condition);
        }

        if (order.Count > 0)
        {
            sql.Append($"\nORDER BY {string.Join(", ", order)}");
        }

        return sql.Build();
    }

    /// <summary>
    /// The slice of the last records of an information register: for every combination of
    /// dimensions the record with the greatest period that is not after the moment. A
    /// combination without such a record is absent.
    /// </summary>
    public SqlStatement SliceLast<T>(RegisterMoment moment, Expression<Func<T, bool>>? condition = null)
        where T : InformationRecord =>
        Slice(_model.Get(typeof(T), RegisterKind.Information), moment, last: true, condition);

    /// <summary>
    /// The slice of the first records of an information register: for every combination of
    /// dimensions the record with the least period that is not before the moment.
    /// </summary>
    public SqlStatement SliceFirst<T>(RegisterMoment moment, Expression<Func<T, bool>>? condition = null)
        where T : InformationRecord =>
        Slice(_model.Get(typeof(T), RegisterKind.Information), moment, last: false, condition);

    /// <summary>
    /// The balances of a balance register: for every combination of dimensions the resources
    /// carry the sum of the incomes minus the expenses with a period not after the moment. A
    /// combination where every balance is zero is absent.
    /// </summary>
    public SqlStatement Balance<T>(RegisterMoment moment, Expression<Func<T, bool>>? condition = null)
        where T : AccumulationRecord
    {
        var register = BalanceRegister(typeof(T), nameof(Balance));
        var dimensions = register.Dimensions.Select(field => field.ColumnName).ToList();
        var balances = register.Resources.Select(field => $"{Sum(Signed(field), field)} AS {field.QuotedColumnName}");
        var sql = new SqlText();
        var period = sql.Param(moment.Value);

        var outer = new List<string>();
        outer.AddRange(dimensions.Select(Naming.Quote));
        outer.Add($"{period} AS \"period\"");
        outer.AddRange(register.Resources.Select(field => field.QuotedColumnName));

        sql.Append("SELECT ").Append(string.Join(", ", outer))
            .Append("\nFROM (\n    SELECT ")
            .Append(string.Join(", ", dimensions.Select(Naming.Quote).Concat(balances)))
            .Append($"\n    FROM {register.QuotedTableName}\n    WHERE \"period\" {Operator(moment, before: true)} {period}");
        WriteCondition(sql, register, condition);
        if (dimensions.Count > 0)
        {
            sql.Append($"\n    GROUP BY {QuoteColumns(dimensions)}");
        }

        sql.Append("\n) \"balance\"\nWHERE ").Append(AllZero(register.Resources.Select(field => field.ColumnName)));
        return sql.Build();
    }

    /// <summary>
    /// The turnovers of an accumulation register for the records with a period from
    /// <paramref name="begin"/> (included) to <paramref name="end"/> (not included). A balance
    /// register answers the income and the expense of every resource, a turnover register its
    /// turnover. A combination of dimensions where every value is zero is absent.
    /// </summary>
    public SqlStatement Turnovers<T>(
        DateTimeOffset begin,
        DateTimeOffset end,
        TurnoverPeriodicity periodicity = TurnoverPeriodicity.None,
        Expression<Func<T, bool>>? condition = null)
        where T : AccumulationRecord
    {
        var register = _model.Get(typeof(T), RegisterKind.Accumulation);
        ValidateRange(begin, end);

        var sql = new SqlText();
        var timeZone = sql.Param(_timeZoneId);
        var byRecorder = periodicity == TurnoverPeriodicity.Record;
        var bucket = periodicity == TurnoverPeriodicity.None ? null : Bucket(periodicity);
        var dimensions = register.Dimensions.Select(field => field.ColumnName).ToList();
        var sums = TurnoverSums(register);
        var grouping = Grouping(bucket, byRecorder, dimensions);

        var result = new List<string>();
        if (bucket is not null)
        {
            result.Add($"\"bucket_local\" AT TIME ZONE {timeZone} AS \"period\"");
        }

        if (byRecorder)
        {
            result.Add("\"recorder\"");
        }

        result.AddRange(dimensions.Select(Naming.Quote));
        result.AddRange(sums.Select(sum => Naming.Quote(sum.Alias)));

        sql.Append("WITH \"src\" AS (\n    SELECT ").Append(string.Join(", ", SourceColumns(register, byRecorder, timeZone)))
            .Append($"\n    FROM {register.QuotedTableName}\n    WHERE \"period\" >= {sql.Param(begin)} AND \"period\" < {sql.Param(end)}");
        WriteCondition(sql, register, condition);
        sql.Append("\n),\n\"movements\" AS (\n    SELECT ")
            .Append(string.Join(", ", GroupColumns(grouping, sums)))
            .Append("\n    FROM \"src\"");
        if (grouping.Count > 0)
        {
            sql.Append("\n    GROUP BY ").Append(string.Join(", ", grouping.Select(group => group.Expression)));
        }

        sql.Append("\n)\nSELECT ").Append(string.Join(", ", result))
            .Append("\nFROM \"movements\"\nWHERE ").Append(AllZero(sums.Select(sum => sum.Alias)));
        return sql.Build();
    }

    /// <summary>
    /// The balances and the turnovers of a balance register for the records with a period from
    /// <paramref name="begin"/> (included) to <paramref name="end"/> (not included): the balance
    /// at the start of every interval, the income, the expense, the turnover and the balance at
    /// its end. A combination that had a balance before the period but no movements in it gets
    /// the first interval. A row where every value is zero is absent.
    /// </summary>
    /// <exception cref="NotSupportedException">The rows are asked per recorder: one recorder has no interval of its own.</exception>
    public SqlStatement BalanceAndTurnovers<T>(
        DateTimeOffset begin,
        DateTimeOffset end,
        TurnoverPeriodicity periodicity = TurnoverPeriodicity.None,
        Expression<Func<T, bool>>? condition = null)
        where T : AccumulationRecord
    {
        var register = BalanceRegister(typeof(T), nameof(BalanceAndTurnovers));
        ValidateRange(begin, end);
        if (periodicity == TurnoverPeriodicity.Record)
        {
            throw new NotSupportedException("Balances and turnovers cannot be split by recorder: ask for intervals or for the whole period.");
        }

        var sql = new SqlText();
        var timeZone = sql.Param(_timeZoneId);
        var from = sql.Param(begin);
        var to = sql.Param(end);
        var grouped = periodicity != TurnoverPeriodicity.None;
        var bucket = grouped ? Bucket(periodicity) : null;
        var dimensions = register.Dimensions.Select(field => field.ColumnName).ToList();
        var resources = register.Resources;
        var sums = TurnoverSums(register);
        var grouping = Grouping(bucket, byRecorder: false, dimensions);
        var partition = dimensions.Count == 0 ? string.Empty : $"PARTITION BY {QuoteColumns(dimensions)} ";

        // The movements and the opening balances come together as rows of one table, keyed by
        // interval and dimensions: a combination without movements keeps its opening balance
        // on the first interval, and NULL dimensions group as they do everywhere.
        var key = new List<string>();
        var movements = new List<string>();
        var opening = new List<string>();
        if (grouped)
        {
            key.Add("\"bucket_local\"");
            movements.Add("\"bucket_local\"");
            var first = RegisterPeriod.Normalize(PeriodicityOf(periodicity), begin, _timeZone).DateTime;
            opening.Add($"{sql.ParamLocal(first)} AS \"bucket_local\"");
        }

        key.AddRange(dimensions.Select(Naming.Quote));
        movements.AddRange(dimensions.Select(Naming.Quote));
        opening.AddRange(dimensions.Select(Naming.Quote));

        var perInterval = new List<string>();
        var running = new List<string> { "\"per_interval\".*" };
        var result = new List<string>();
        var nonZero = new List<string>();
        if (grouped)
        {
            result.Add($"\"bucket_local\" AT TIME ZONE {timeZone} AS \"period\"");
        }

        result.AddRange(dimensions.Select(Naming.Quote));
        foreach (var resource in resources)
        {
            var type = resource.SqlType;
            var openingColumn = Naming.Quote(Opening(resource));
            var income = Naming.Quote(Income(resource));
            var expense = Naming.Quote(Expense(resource));
            var balanceBegin = Naming.Quote(BalanceBegin(resource));
            var balanceEnd = Naming.Quote(BalanceEnd(resource));

            movements.Add($"CAST(NULL AS {type}) AS {openingColumn}");
            movements.Add(income);
            movements.Add(expense);
            opening.Add(openingColumn);
            opening.Add($"CAST(NULL AS {type}) AS {income}");
            opening.Add($"CAST(NULL AS {type}) AS {expense}");
            perInterval.Add($"COALESCE(SUM({openingColumn}), 0) AS {openingColumn}");
            perInterval.Add($"COALESCE(SUM({income}), 0) AS {income}");
            perInterval.Add($"COALESCE(SUM({expense}), 0) AS {expense}");

            // The balance at the start of an interval is the opening balance of the dimensions
            // plus the turnovers of every earlier interval.
            var total = $"COALESCE(MAX({openingColumn}) OVER ({partition}), 0)";
            var start = grouped
                ? $"{total} + COALESCE(SUM({income} - {expense}) OVER ({partition}ORDER BY \"bucket_local\" ROWS BETWEEN UNBOUNDED PRECEDING AND 1 PRECEDING), 0)"
                : total;
            running.Add($"{start} AS {balanceBegin}");
            result.Add(balanceBegin);
            result.Add(income);
            result.Add(expense);
            result.Add($"{income} - {expense} AS {Naming.Quote(Turnover(resource))}");
            result.Add($"{balanceBegin} + {income} - {expense} AS {balanceEnd}");
            nonZero.AddRange([BalanceBegin(resource), Income(resource), Expense(resource)]);
        }

        sql.Append("WITH \"src\" AS (\n    SELECT ").Append(string.Join(", ", SourceColumns(register, byRecorder: false, timeZone)))
            .Append($"\n    FROM {register.QuotedTableName}\n    WHERE \"period\" >= {from} AND \"period\" < {to}");
        WriteCondition(sql, register, condition);
        sql.Append("\n),\n\"movements\" AS (\n    SELECT ").Append(string.Join(", ", GroupColumns(grouping, sums)))
            .Append("\n    FROM \"src\"");
        if (grouping.Count > 0)
        {
            sql.Append("\n    GROUP BY ").Append(string.Join(", ", grouping.Select(group => group.Expression)));
        }

        sql.Append("\n),\n\"opening\" AS (\n    SELECT ")
            .Append(string.Join(", ", dimensions.Select(Naming.Quote)
                .Concat(resources.Select(field => $"{Sum(Signed(field), field)} AS {Naming.Quote(Opening(field))}"))))
            .Append($"\n    FROM {register.QuotedTableName}\n    WHERE \"period\" < {from}");
        WriteCondition(sql, register, condition);
        if (dimensions.Count > 0)
        {
            sql.Append($"\n    GROUP BY {QuoteColumns(dimensions)}");
        }

        sql.Append("\n),\n\"united\" AS (\n    SELECT ").Append(string.Join(", ", movements))
            .Append("\n    FROM \"movements\"\n    UNION ALL\n    SELECT ").Append(string.Join(", ", opening))
            .Append("\n    FROM \"opening\"\n),\n\"per_interval\" AS (\n    SELECT ")
            .Append(string.Join(", ", key.Concat(perInterval)))
            .Append("\n    FROM \"united\"");
        if (key.Count > 0)
        {
            sql.Append("\n    GROUP BY ").Append(string.Join(", ", key));
        }

        sql.Append("\n),\n\"running\" AS (\n    SELECT ").Append(string.Join(",\n        ", running))
            .Append("\n    FROM \"per_interval\"\n)\nSELECT ").Append(string.Join(", ", result))
            .Append("\nFROM \"running\"\nWHERE ").Append(AllZero(nonZero));
        return sql.Build();
    }

    internal static string CreateTable(RegisterDefinition register)
    {
        var key = new HashSet<string>(register.KeyColumns, StringComparer.Ordinal);
        var columns = new List<string>();
        if (register.IsPeriodic)
        {
            columns.Add("    \"period\" timestamptz NOT NULL");
        }

        if (register.HasRecorder)
        {
            columns.Add("    \"recorder\" uuid NOT NULL");
            columns.Add("    \"line_number\" integer NOT NULL");
        }

        if (register.HasMovement)
        {
            columns.Add("    \"movement\" smallint NOT NULL");
        }

        columns.AddRange(register.Fields.Select(field =>
            $"    {field.QuotedColumnName} {field.SqlType}{(key.Contains(field.ColumnName) ? " NOT NULL" : string.Empty)}"));
        columns.Add($"    CONSTRAINT {Naming.Quote("pk_" + register.Name)} PRIMARY KEY ({QuoteColumns(register.KeyColumns)})");
        return $"CREATE TABLE IF NOT EXISTS {register.QuotedTableName} (\n{string.Join(",\n", columns)}\n);";
    }

    private static string CreateIndex(RegisterDefinition register) =>
        $"CREATE INDEX IF NOT EXISTS {Naming.Quote("ix_" + register.Name + "_dims")} ON {register.QuotedTableName} " +
        $"({QuoteColumns(register.Dimensions.Select(field => field.ColumnName).Concat(["period"]))});";

    internal SqlStatement DeleteByRecorder(RegisterDefinition register, Guid recorder)
    {
        var sql = new SqlText();
        sql.Append($"DELETE FROM {register.QuotedTableName} WHERE \"recorder\" = {sql.Param(recorder)}");
        return sql.Build();
    }

    internal SqlStatement DeleteByCondition(RegisterDefinition register, LambdaExpression condition)
    {
        var sql = new SqlText();
        sql.Append($"DELETE FROM {register.QuotedTableName}\nWHERE ");
        FilterTranslator.Append(sql, register, condition);
        return sql.Build();
    }

    /// <summary>
    /// Inserts prepared records. With <paramref name="overwrite"/>, a record with the key of a
    /// stored one replaces it, as a register with independent write mode needs.
    /// </summary>
    internal SqlStatement Insert(RegisterDefinition register, IReadOnlyList<InformationRecord> records, bool overwrite)
    {
        var sql = new SqlText();
        var columns = ColumnNames(register);
        var rows = new List<string>(records.Count);
        foreach (var record in records)
        {
            var values = new List<string>(columns.Count);
            if (register.IsPeriodic)
            {
                values.Add(sql.Param(record.Period));
            }

            if (register.HasRecorder)
            {
                values.Add(sql.Param(record.Recorder));
                values.Add(sql.Param(record.LineNumber));
            }

            if (register.HasMovement)
            {
                values.Add(sql.Param(((AccumulationRecord)record).Movement));
            }

            values.AddRange(register.Fields.Select(field => sql.Param(field.Property.GetValue(record))));
            rows.Add($"    ({string.Join(", ", values)})");
        }

        sql.Append($"INSERT INTO {register.QuotedTableName} ({QuoteColumns(columns)})\nVALUES\n").Append(string.Join(",\n", rows));
        if (overwrite)
        {
            var changed = register.Fields
                .Where(field => field.Kind != RegisterFieldKind.Dimension)
                .Select(field => $"{field.QuotedColumnName} = EXCLUDED.{field.QuotedColumnName}")
                .ToList();
            sql.Append($"\nON CONFLICT ({QuoteColumns(register.KeyColumns)}) DO ")
                .Append(changed.Count == 0 ? "NOTHING" : $"UPDATE SET {string.Join(", ", changed)}");
        }

        return sql.Build();
    }

    private RegisterDefinition BalanceRegister(Type recordType, string operation)
    {
        var register = _model.Get(recordType, RegisterKind.Accumulation);
        if (register.AccumulationKind != AccumulationRegisterKind.Balance)
        {
            throw new InvalidOperationException(
                $"'{recordType.FullName}' is a turnover register and has no balances: {operation} needs a balance register.");
        }

        return register;
    }

    private static SqlStatement Slice(RegisterDefinition register, RegisterMoment moment, bool last, LambdaExpression? condition)
    {
        if (!register.IsPeriodic)
        {
            throw new InvalidOperationException($"'{register.RecordType.FullName}' has no periodicity, so it has no slices.");
        }

        var direction = last ? "DESC" : "ASC";
        var order = new List<string>();
        order.AddRange(register.Dimensions.Select(field => field.QuotedColumnName));
        order.Add($"\"period\" {direction}");
        if (register.HasRecorder)
        {
            order.Add($"\"recorder\" {direction} NULLS LAST");
            order.Add($"\"line_number\" {direction}");
        }

        var sql = new SqlText();
        sql.Append("SELECT ");
        // DISTINCT ON answers one row per combination of dimensions: the first one in the order below.
        if (register.Dimensions.Count > 0)
        {
            sql.Append($"DISTINCT ON ({QuoteColumns(register.Dimensions.Select(field => field.ColumnName))}) ");
        }

        sql.Append(QuoteColumns(ColumnNames(register)))
            .Append($"\nFROM {register.QuotedTableName}\nWHERE \"period\" {Operator(moment, before: last)} {sql.Param(moment.Value)}");
        WriteCondition(sql, register, condition);
        sql.Append($"\nORDER BY {string.Join(", ", order)}");
        if (register.Dimensions.Count == 0)
        {
            sql.Append("\nLIMIT 1");
        }

        return sql.Build();
    }

    /// <summary>The columns every statement selects or inserts: the standard ones, then the fields.</summary>
    private static List<string> ColumnNames(RegisterDefinition register)
    {
        var columns = new List<string>();
        if (register.IsPeriodic)
        {
            columns.Add("period");
        }

        if (register.HasRecorder)
        {
            columns.AddRange(["recorder", "line_number"]);
        }

        if (register.HasMovement)
        {
            columns.Add("movement");
        }

        columns.AddRange(register.Fields.Select(field => field.ColumnName));
        return columns;
    }

    /// <summary>The columns of a record in a range: the period as local wall clock time comes first.</summary>
    private static List<string> SourceColumns(RegisterDefinition register, bool byRecorder, string timeZone)
    {
        var columns = new List<string> { $"\"period\" AT TIME ZONE {timeZone} AS \"local\"" };
        if (byRecorder)
        {
            columns.Add("\"recorder\"");
        }

        columns.AddRange(register.Dimensions.Select(field => field.QuotedColumnName));
        if (register.HasMovement)
        {
            columns.Add("\"movement\"");
        }

        columns.AddRange(register.Resources.Select(field => field.QuotedColumnName));
        return columns;
    }

    /// <summary>What the movements of a range are grouped by: the interval, the recorder, the dimensions.</summary>
    private static List<(string Expression, string? Alias)> Grouping(string? bucket, bool byRecorder, List<string> dimensions)
    {
        var grouping = new List<(string Expression, string? Alias)>();
        if (bucket is not null)
        {
            grouping.Add((bucket, "bucket_local"));
        }

        if (byRecorder)
        {
            grouping.Add(("\"recorder\"", null));
        }

        grouping.AddRange(dimensions.Select(column => (Naming.Quote(column), (string?)null)));
        return grouping;
    }

    private static IEnumerable<string> GroupColumns(
        List<(string Expression, string? Alias)> grouping,
        List<(string Alias, string Expression)> sums) =>
        grouping.Select(group => group.Alias is null ? group.Expression : $"{group.Expression} AS \"{group.Alias}\"")
            .Concat(sums.Select(sum => $"{sum.Expression} AS {Naming.Quote(sum.Alias)}"));

    /// <summary>The start of the interval of a local time, as a timestamp without time zone.</summary>
    private static string Bucket(TurnoverPeriodicity periodicity) => periodicity switch
    {
        TurnoverPeriodicity.Record => "\"local\"",
        TurnoverPeriodicity.Day => "date_trunc('day', \"local\")",
        TurnoverPeriodicity.Week => "date_trunc('week', \"local\")",
        TurnoverPeriodicity.Decade => "date_trunc('month', \"local\") + LEAST((EXTRACT(DAY FROM \"local\")::int - 1) / 10, 2) * INTERVAL '10 days'",
        TurnoverPeriodicity.Month => "date_trunc('month', \"local\")",
        TurnoverPeriodicity.Quarter => "date_trunc('quarter', \"local\")",
        TurnoverPeriodicity.HalfYear => "date_trunc('year', \"local\") + ((EXTRACT(MONTH FROM \"local\")::int - 1) / 6) * INTERVAL '6 months'",
        TurnoverPeriodicity.Year => "date_trunc('year', \"local\")",
        _ => throw new ArgumentOutOfRangeException(nameof(periodicity), periodicity, "A turnover table has no such periodicity."),
    };

    private static RegisterPeriodicity PeriodicityOf(TurnoverPeriodicity periodicity) => periodicity switch
    {
        TurnoverPeriodicity.Record => RegisterPeriodicity.Second,
        TurnoverPeriodicity.Day => RegisterPeriodicity.Day,
        TurnoverPeriodicity.Week => RegisterPeriodicity.Week,
        TurnoverPeriodicity.Decade => RegisterPeriodicity.Decade,
        TurnoverPeriodicity.Month => RegisterPeriodicity.Month,
        TurnoverPeriodicity.Quarter => RegisterPeriodicity.Quarter,
        TurnoverPeriodicity.HalfYear => RegisterPeriodicity.HalfYear,
        TurnoverPeriodicity.Year => RegisterPeriodicity.Year,
        _ => throw new ArgumentOutOfRangeException(nameof(periodicity), periodicity, "A turnover table has no such periodicity."),
    };

    /// <summary>
    /// The comparison of a period with a moment: a boundary leaves the records with the period
    /// equal to it on the side after it.
    /// </summary>
    private static string Operator(RegisterMoment moment, bool before) =>
        before ? (moment.IsBoundary ? "<" : "<=") : (moment.IsBoundary ? ">=" : ">");

    private static void WriteCondition(SqlText sql, RegisterDefinition register, LambdaExpression? condition)
    {
        if (condition is not null)
        {
            sql.Append(" AND ");
            FilterTranslator.Append(sql, register, condition);
        }
    }

    /// <summary>Rows where every given column is zero have nothing to show.</summary>
    private static string AllZero(IEnumerable<string> columns)
    {
        var quoted = columns.Select(Naming.Quote).ToList();
        return $"NOT ({string.Join(" = 0 AND ", quoted)} = 0)";
    }

    private static string QuoteColumns(IEnumerable<string> columns) => string.Join(", ", columns.Select(Naming.Quote));

    private static string Sum(string expression, RegisterField field) => $"CAST(COALESCE(SUM({expression}), 0) AS {field.SqlType})";

    private static string Signed(RegisterField field) =>
        $"CASE WHEN \"movement\" = {(int)MovementType.Income} THEN {field.QuotedColumnName} ELSE -{field.QuotedColumnName} END";

    private static string Income(RegisterField field) => field.ColumnName + "_income";

    private static string Expense(RegisterField field) => field.ColumnName + "_expense";

    private static string Turnover(RegisterField field) => field.ColumnName + "_turnover";

    private static string Opening(RegisterField field) => field.ColumnName + "_opening";

    private static string BalanceBegin(RegisterField field) => field.ColumnName + "_balance_begin";

    private static string BalanceEnd(RegisterField field) => field.ColumnName + "_balance_end";

    private static List<(string Alias, string Expression)> TurnoverSums(RegisterDefinition register)
    {
        const string income = "CASE WHEN \"movement\" = 1 THEN {0} ELSE 0 END";
        const string expense = "CASE WHEN \"movement\" = 2 THEN {0} ELSE 0 END";
        return register.AccumulationKind == AccumulationRegisterKind.Balance
            ? register.Resources.SelectMany(field => new[]
            {
                (Income(field), Sum(string.Format(CultureInfo.InvariantCulture, income, field.QuotedColumnName), field)),
                (Expense(field), Sum(string.Format(CultureInfo.InvariantCulture, expense, field.QuotedColumnName), field)),
            }).ToList()
            : register.Resources.Select(field => (Turnover(field), Sum(field.QuotedColumnName, field))).ToList();
    }

    private static void ValidateRange(DateTimeOffset begin, DateTimeOffset end)
    {
        if (end < begin)
        {
            throw new ArgumentException("The end of a period cannot be before its begin.", nameof(end));
        }
    }

    private static string ToIanaId(TimeZoneInfo timeZone)
    {
        if (timeZone.HasIanaId)
        {
            return timeZone.Id;
        }

        if (TimeZoneInfo.TryConvertWindowsIdToIanaId(timeZone.Id, out var ianaId))
        {
            return ianaId;
        }

        if (timeZone.BaseUtcOffset == TimeSpan.Zero && !timeZone.SupportsDaylightSavingTime)
        {
            return "UTC";
        }

        throw new NotSupportedException(
            $"The time zone '{timeZone.Id}' has no IANA id, which PostgreSQL needs to count days and months of the turnover tables.");
    }
}
