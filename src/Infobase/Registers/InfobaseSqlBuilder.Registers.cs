using System.Globalization;
using System.Linq.Expressions;
using Infobase.Registers;

namespace Infobase;

public sealed partial class InfobaseSqlBuilder
{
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
    /// The balances of a balance register: for every combination of the dimensions of its
    /// grouping, all of them by default, the resources carry the sum of the incomes minus the
    /// expenses with a period not after the moment. A combination where every balance is zero is
    /// absent. When the register keeps totals and the condition is over the dimensions alone, the
    /// balance is read from the totals of the interval of the moment and the movements since the
    /// start of the interval. A condition over the columns leaves out the rows that do not match it.
    /// </summary>
    /// <exception cref="NotSupportedException">
    /// The grouping names a property that is not a dimension of the register, or the condition
    /// over the columns a property that is not a column of the balance.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// The balance is read from the totals, which start where the rounding says, and the store has
    /// not read the rules of its time zone yet: a session of the store reads them before it rounds
    /// a period, and <see cref="InfobaseStore.ReadTimeZoneAsync"/> reads them for an application
    /// which runs the statement its own way.
    /// </exception>
    public SqlStatement Balance<T>(
        RegisterMoment moment,
        Expression<Func<T, bool>>? condition = null,
        Expression<Func<T, object?>>? grouping = null,
        Expression<Func<T, bool>>? having = null)
        where T : AccumulationRecord
    {
        var register = BalanceRegister(typeof(T), nameof(Balance));
        var dimensions = Grouped(register, grouping);
        var sql = new SqlText();
        var period = sql.Param(moment.Value);

        var columns = new List<(string Column, string Expression)>();
        columns.AddRange(dimensions.Select(field => (field.ColumnName, field.QuotedColumnName)));
        columns.Add(("period", period));
        columns.AddRange(register.Resources.Select(field => (field.ColumnName, field.QuotedColumnName)));

        sql.Append("SELECT ").Append(string.Join(", ", columns.Select(SelectItem))).Append("\nFROM (");
        AppendBalance(sql, register, dimensions.Select(field => field.ColumnName).ToList(), moment, period, condition, "    ");
        sql.Append("\n) \"balance\"\nWHERE ").Append(AllZero(register.Resources.Select(field => field.ColumnName)));
        AppendHaving(sql, register, row: register, columns, "balance", having);
        return sql.Build();
    }

    /// <summary>
    /// Appends, indented, the query of the balance of every combination of the dimensions of a
    /// grouping at a moment: the sum of the movements, or, when the register keeps totals and the
    /// condition is over the dimensions alone, the totals of the interval of the moment and the
    /// movements since the start of the interval.
    /// </summary>
    private void AppendBalance(
        SqlText sql,
        RegisterDefinition register,
        List<string> dimensions,
        RegisterMoment moment,
        string period,
        LambdaExpression? condition,
        string indent)
    {
        if (UsesTotals(register, condition))
        {
            AppendTotalsBalance(sql, register, dimensions, moment, period, condition, indent);
            return;
        }

        AppendSumOfMovements(sql, register, dimensions, moment, period, condition, indent);
    }

    /// <summary>Appends, indented, the sum of the signed movements up to a moment, per combination of dimensions.</summary>
    private static void AppendSumOfMovements(
        SqlText sql,
        RegisterDefinition register,
        List<string> dimensions,
        RegisterMoment moment,
        string period,
        LambdaExpression? condition,
        string indent)
    {
        sql.Append($"\n{indent}SELECT ").Append(string.Join(", ", dimensions.Select(Naming.Quote)
                .Concat(register.Resources.Select(field => $"{Sum(Signed(field), field)} AS {field.QuotedColumnName}"))))
            .Append($"\n{indent}FROM {register.QuotedTableName}")
            .Append($"\n{indent}WHERE \"period\" {Operator(moment, before: true)} {period}");
        WriteCondition(sql, register, condition);
        if (dimensions.Count > 0)
        {
            sql.Append($"\n{indent}GROUP BY {QuoteColumns(dimensions)}");
        }
    }

    /// <summary>
    /// Appends the balance at a moment from the totals of a register, per combination of the
    /// dimensions of a grouping: the totals are kept per combination of all of them, and sum to
    /// the balance of a part of them. The totals answer only when the interval of the moment is
    /// open, which a row of totals at its start tells; until then the movements are summed as
    /// without totals.
    /// </summary>
    private void AppendTotalsBalance(
        SqlText sql,
        RegisterDefinition register,
        List<string> dimensions,
        RegisterMoment moment,
        string period,
        LambdaExpression? condition,
        string indent)
    {
        var head = dimensions.Select(Naming.Quote).ToList();
        var sums = register.Resources.Select(field => $"{Sum(field.QuotedColumnName, field)} AS {field.QuotedColumnName}");
        var start = sql.Param(RegisterPeriod.Normalize(register.TotalsPeriodicity!.Value, moment.Value, _zone()));
        var covers = $"(SELECT 1 FROM {register.QuotedTotalsTableName} WHERE \"period\" = {start})";
        var inner = indent + "    ";

        sql.Append($"\n{indent}SELECT ").Append(string.Join(", ", head.Concat(sums))).Append($"\n{indent}FROM (");
        AppendSumOfMovements(sql, register, dimensions, moment, period, condition, inner);
        sql.Append($"\n{indent}) \"without_totals\"\n{indent}WHERE NOT EXISTS {covers}");
        if (dimensions.Count > 0)
        {
            sql.Append($"\n{indent}GROUP BY {QuoteColumns(dimensions)}");
        }

        sql.Append($"\n{indent}UNION ALL")
            .Append($"\n{indent}SELECT ").Append(string.Join(", ", head.Concat(sums))).Append($"\n{indent}FROM (")
            .Append($"\n{inner}SELECT ").Append(string.Join(", ", head.Concat(register.Resources.Select(field => field.QuotedColumnName))))
            .Append($"\n{inner}FROM {register.QuotedTotalsTableName}")
            .Append($"\n{inner}WHERE \"period\" = {start}");
        WriteCondition(sql, register, condition);
        sql.Append($"\n{inner}UNION ALL")
            .Append($"\n{inner}SELECT ").Append(string.Join(", ", head.Concat(
                register.Resources.Select(field => $"{Sum(Signed(field), field)} AS {field.QuotedColumnName}"))))
            .Append($"\n{inner}FROM {register.QuotedTableName}")
            .Append($"\n{inner}WHERE \"period\" >= {start} AND \"period\" {Operator(moment, before: true)} {period}");
        WriteCondition(sql, register, condition);
        if (dimensions.Count > 0)
        {
            sql.Append($"\n{inner}GROUP BY {QuoteColumns(dimensions)}");
        }

        sql.Append($"\n{indent}) \"with_totals\"\n{indent}WHERE EXISTS {covers}");
        if (dimensions.Count > 0)
        {
            sql.Append($"\n{indent}GROUP BY {QuoteColumns(dimensions)}");
        }
    }

    /// <summary>
    /// Whether the totals of a register answer a condition: with none, or with one over the
    /// dimensions alone, which selects whole combinations as the totals are kept per combination.
    /// </summary>
    private static bool UsesTotals(RegisterDefinition register, LambdaExpression? condition) =>
        register.HasTotals && (condition is null || FilterTranslator.IsOverDimensions(register, condition));

    /// <summary>
    /// The turnovers of an accumulation register for the records with a period from
    /// <paramref name="begin"/> (included) to <paramref name="end"/> (not included), for every
    /// combination of the dimensions of its grouping, all of them by default. A balance register
    /// answers the income and the expense of every resource, a turnover register its turnover. A
    /// combination where every value is zero is absent. A condition over the columns leaves out
    /// the rows that do not match it.
    /// </summary>
    /// <typeparam name="T">Record class of the register.</typeparam>
    /// <typeparam name="TRow">Class of the rows: a property of it names a column in a condition over the columns.</typeparam>
    /// <exception cref="NotSupportedException">
    /// The grouping names a property that is not a dimension of the register, or the condition
    /// over the columns a property that is not a column of the turnovers.
    /// </exception>
    public SqlStatement Turnovers<T, TRow>(
        DateTimeOffset begin,
        DateTimeOffset end,
        TurnoverPeriodicity periodicity = TurnoverPeriodicity.None,
        Expression<Func<T, bool>>? condition = null,
        Expression<Func<T, object?>>? grouping = null,
        Expression<Func<TRow, bool>>? having = null)
        where T : AccumulationRecord
    {
        var register = _model.Get(typeof(T), RegisterKind.Accumulation);
        ValidateRange(begin, end);

        var sql = new SqlText();
        var timeZone = sql.Param(_timeZoneId);
        var byRecorder = periodicity == TurnoverPeriodicity.Record;
        var bucket = periodicity == TurnoverPeriodicity.None ? null : Bucket(periodicity);
        var dimensions = Grouped(register, grouping).Select(field => field.ColumnName).ToList();
        var sums = TurnoverSums(register);
        var groups = Grouping(bucket, byRecorder, dimensions);

        var columns = new List<(string Column, string Expression)>();
        if (bucket is not null)
        {
            columns.Add(("period", $"\"bucket_local\" AT TIME ZONE {timeZone}"));
        }

        if (byRecorder)
        {
            columns.Add(("recorder", "\"recorder\""));
        }

        columns.AddRange(dimensions.Select(column => (column, Naming.Quote(column))));
        columns.AddRange(sums.Select(sum => (sum.Alias, Naming.Quote(sum.Alias))));

        sql.Append("WITH \"src\" AS (\n    SELECT ").Append(string.Join(", ", SourceColumns(register, byRecorder, timeZone)))
            .Append($"\n    FROM {register.QuotedTableName}\n    WHERE \"period\" >= {sql.Param(begin)} AND \"period\" < {sql.Param(end)}");
        WriteCondition(sql, register, condition);
        sql.Append("\n),\n\"movements\" AS (\n    SELECT ")
            .Append(string.Join(", ", GroupColumns(groups, sums)))
            .Append("\n    FROM \"src\"");
        if (groups.Count > 0)
        {
            sql.Append("\n    GROUP BY ").Append(string.Join(", ", groups.Select(group => group.Expression)));
        }

        sql.Append("\n)\nSELECT ").Append(string.Join(", ", columns.Select(SelectItem)))
            .Append("\nFROM \"movements\"\nWHERE ").Append(AllZero(sums.Select(sum => sum.Alias)));
        AppendHaving(sql, register, _model.Find(typeof(TRow)), columns, "turnovers", having);
        return sql.Build();
    }

    /// <summary>
    /// The balances and the turnovers of a balance register for the records with a period from
    /// <paramref name="begin"/> (included) to <paramref name="end"/> (not included), for every
    /// combination of the dimensions of its grouping, all of them by default: the balance at the
    /// start of every interval, the income, the expense, the turnover and the balance at its end.
    /// A combination that had a balance before the period but no movements in it gets the first
    /// interval. A row where every value is zero is absent. When the register keeps totals and the
    /// condition is over the dimensions alone, the balance at the start is read from them. A
    /// condition over the columns leaves out the rows that do not match it.
    /// </summary>
    /// <typeparam name="T">Record class of the register.</typeparam>
    /// <typeparam name="TRow">Class of the rows: a property of it names a column in a condition over the columns.</typeparam>
    /// <exception cref="NotSupportedException">
    /// The rows are asked per recorder: one recorder has no interval of its own. Or the grouping
    /// names a property that is not a dimension of the register, or the condition over the columns
    /// a property that is not a column of the balances and turnovers.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// The rows are split by intervals or read from the totals, and the store has not read the
    /// rules of its time zone yet: a session of the store reads them before it rounds a period,
    /// and <see cref="InfobaseStore.ReadTimeZoneAsync"/> reads them for an application which runs
    /// the statement its own way.
    /// </exception>
    public SqlStatement BalanceAndTurnovers<T, TRow>(
        DateTimeOffset begin,
        DateTimeOffset end,
        TurnoverPeriodicity periodicity = TurnoverPeriodicity.None,
        Expression<Func<T, bool>>? condition = null,
        Expression<Func<T, object?>>? grouping = null,
        Expression<Func<TRow, bool>>? having = null)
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
        var dimensions = Grouped(register, grouping).Select(field => field.ColumnName).ToList();
        var resources = register.Resources;
        var sums = TurnoverSums(register);
        var groups = Grouping(bucket, byRecorder: false, dimensions);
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
            var first = RegisterPeriod.Bucket(PeriodicityOf(periodicity), begin, _zone());
            opening.Add($"{sql.ParamLocal(first)} AS \"bucket_local\"");
        }

        key.AddRange(dimensions.Select(Naming.Quote));
        movements.AddRange(dimensions.Select(Naming.Quote));
        opening.AddRange(dimensions.Select(Naming.Quote));

        var perInterval = new List<string>();
        var running = new List<string> { "\"per_interval\".*" };
        var columns = new List<(string Column, string Expression)>();
        var nonZero = new List<string>();
        if (grouped)
        {
            columns.Add(("period", $"\"bucket_local\" AT TIME ZONE {timeZone}"));
        }

        columns.AddRange(dimensions.Select(column => (column, Naming.Quote(column))));
        foreach (var resource in resources)
        {
            var type = resource.SqlType;
            var openingColumn = Naming.Quote(Opening(resource));
            var income = Naming.Quote(Income(resource));
            var expense = Naming.Quote(Expense(resource));
            var balanceBegin = Naming.Quote(BalanceBegin(resource));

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
            nonZero.AddRange([BalanceBegin(resource), Income(resource), Expense(resource)]);
            columns.Add((BalanceBegin(resource), balanceBegin));
            columns.Add((Income(resource), income));
            columns.Add((Expense(resource), expense));
            columns.Add((Turnover(resource), $"{income} - {expense}"));
            columns.Add((BalanceEnd(resource), $"{balanceBegin} + {income} - {expense}"));
        }

        sql.Append("WITH \"src\" AS (\n    SELECT ").Append(string.Join(", ", SourceColumns(register, byRecorder: false, timeZone)))
            .Append($"\n    FROM {register.QuotedTableName}\n    WHERE \"period\" >= {from} AND \"period\" < {to}");
        WriteCondition(sql, register, condition);
        sql.Append("\n),\n\"movements\" AS (\n    SELECT ").Append(string.Join(", ", GroupColumns(groups, sums)))
            .Append("\n    FROM \"src\"");
        if (groups.Count > 0)
        {
            sql.Append("\n    GROUP BY ").Append(string.Join(", ", groups.Select(group => group.Expression)));
        }

        if (UsesTotals(register, condition))
        {
            sql.Append("\n),\n\"opening\" AS (\n    SELECT ")
                .Append(string.Join(", ", dimensions.Select(Naming.Quote)
                    .Concat(resources.Select(field => $"{field.QuotedColumnName} AS {Naming.Quote(Opening(field))}"))))
                .Append("\n    FROM (");
            AppendBalance(sql, register, dimensions, RegisterMoment.StartOf(begin), from, condition, "        ");
            sql.Append("\n    ) \"balance\"");
        }
        else
        {
            sql.Append("\n),\n\"opening\" AS (\n    SELECT ")
                .Append(string.Join(", ", dimensions.Select(Naming.Quote)
                    .Concat(resources.Select(field => $"{Sum(Signed(field), field)} AS {Naming.Quote(Opening(field))}"))))
                .Append($"\n    FROM {register.QuotedTableName}\n    WHERE \"period\" < {from}");
            WriteCondition(sql, register, condition);
            if (dimensions.Count > 0)
            {
                sql.Append($"\n    GROUP BY {QuoteColumns(dimensions)}");
            }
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
            .Append("\n    FROM \"per_interval\"\n)\nSELECT ").Append(string.Join(", ", columns.Select(SelectItem)))
            .Append("\nFROM \"running\"\nWHERE ").Append(AllZero(nonZero));
        AppendHaving(sql, register, _model.Find(typeof(TRow)), columns, "balances and turnovers", having);
        return sql.Build();
    }

    /// <summary>The schema of the registers and the table and the index of every register.</summary>
    private string RegisterScript()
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

            if (register.HasTotals)
            {
                sql.AppendLine(CreateTotalsTable(register));
                sql.AppendLine(CreatePeriodIndex(register));
            }

            if (_tenancy is not null)
            {
                sql.AppendLine(RowSecurity("reg", register.Name));
                if (register.HasTotals)
                {
                    sql.AppendLine(RowSecurity("reg", register.Name + "_totals"));
                }
            }
        }

        return sql.Build().Text;
    }

    private string CreateTable(RegisterDefinition register)
    {
        var key = new HashSet<string>(register.KeyColumns, StringComparer.Ordinal);
        var columns = new List<string>();
        if (_tenancy is not null)
        {
            columns.Add($"    {_tenancy.QuotedColumnName} uuid NOT NULL");
        }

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

    private string CreateIndex(RegisterDefinition register) =>
        $"CREATE INDEX IF NOT EXISTS {Naming.Quote("ix_" + register.Name + "_dims")} ON {register.QuotedTableName} " +
        $"({QuoteColumns(WithTenant(register.Dimensions.Select(field => field.ColumnName).Concat(["period"])))});";

    // A combination with a NULL dimension has no row of totals, and a balance is never NULL.
    private string CreateTotalsTable(RegisterDefinition register)
    {
        var columns = new List<string>();
        if (_tenancy is not null)
        {
            columns.Add($"    {_tenancy.QuotedColumnName} uuid NOT NULL");
        }

        columns.Add("    \"period\" timestamptz NOT NULL");
        columns.AddRange(register.Dimensions.Select(field => $"    {field.QuotedColumnName} {field.SqlType} NOT NULL"));
        columns.AddRange(register.Resources.Select(field => $"    {field.QuotedColumnName} {field.SqlType} NOT NULL"));
        columns.Add($"    CONSTRAINT {Naming.Quote("pk_" + register.Name + "_totals")} PRIMARY KEY ({QuoteColumns(TotalsKey(register))})");
        return $"CREATE TABLE IF NOT EXISTS {register.QuotedTotalsTableName} (\n{string.Join(",\n", columns)}\n);";
    }

    // The movements of one interval, which every balance from the totals reads, are found by the period alone.
    private string CreatePeriodIndex(RegisterDefinition register) =>
        $"CREATE INDEX IF NOT EXISTS {Naming.Quote("ix_" + register.Name + "_period")} ON {register.QuotedTableName} ({QuoteColumns(WithTenant(["period"]))});";

    /// <summary>
    /// The columns of the key of the totals table: the tenant of the store when it keeps tenants,
    /// the interval, then the dimensions.
    /// </summary>
    private List<string> TotalsKey(RegisterDefinition register) =>
        WithTenant(["period", .. register.Dimensions.Select(field => field.ColumnName)]);

    /// <summary>The columns of the totals table: the key, then the resources.</summary>
    private List<string> TotalsColumns(RegisterDefinition register) =>
        [.. TotalsKey(register), .. register.Resources.Select(field => field.ColumnName)];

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
    /// The ids among the given ones that name no stored element of the catalog or no stored
    /// document of the document kind a field refers to: what a write refuses before it writes
    /// anything. In a store that keeps tenants the policy of the table leaves the rows of the
    /// other tenants out.
    /// </summary>
    /// <param name="field">A field of the register which is a reference.</param>
    /// <param name="ids">The ids the records of the set hold in the field, each once.</param>
    internal SqlStatement MissingReferences(RegisterField field, IReadOnlyList<Guid> ids)
    {
        var sql = new SqlText();
        sql.Append("SELECT DISTINCT \"source\".\"id\"\n")
            .Append($"FROM unnest({sql.ParamArray(typeof(Guid), ids.Select(id => (object?)id).ToArray())}) AS \"source\" (\"id\")\n")
            .Append($"WHERE NOT EXISTS (SELECT 1 FROM {_model.ReferenceTarget(field.Reference!).QuotedTableName} \"stored\" WHERE \"stored\".\"id\" = \"source\".\"id\")");
        return sql.Build();
    }

    /// <summary>
    /// Inserts prepared records. With <paramref name="overwrite"/>, a record with the key of a
    /// stored one replaces it, as a register with independent write mode needs. The tenant of the
    /// new rows is that of the transaction.
    /// </summary>
    internal SqlStatement Insert(RegisterDefinition register, IReadOnlyList<InformationRecord> records, bool overwrite)
    {
        var sql = new SqlText();
        var columns = WithTenant(ColumnNames(register));
        var rows = new List<string>(records.Count);
        foreach (var record in records)
        {
            var values = new List<string>(columns.Count);
            if (_tenancy is not null)
            {
                values.Add(_tenancy.Value);
            }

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

    /// <summary>
    /// Locks the totals table for a write that corrects the totals: other writes go on, but the
    /// opening of an interval and a recalculation wait for the write to end.
    /// </summary>
    internal SqlStatement LockTotalsForWrite(RegisterDefinition register) =>
        new SqlText().Append($"LOCK TABLE {register.QuotedTotalsTableName} IN ROW EXCLUSIVE MODE").Build();

    /// <summary>
    /// Locks the totals table against every other write: a recalculation, and a write that builds
    /// the totals, read and write them as a whole.
    /// </summary>
    internal SqlStatement LockTotals(RegisterDefinition register) =>
        new SqlText().Append($"LOCK TABLE {register.QuotedTotalsTableName} IN EXCLUSIVE MODE").Build();

    /// <summary>
    /// The horizon of the totals of a register: the latest start of an interval they cover, or
    /// nothing when there are none.
    /// </summary>
    internal SqlStatement TotalsHorizon(RegisterDefinition register) =>
        new SqlText().Append($"SELECT MAX(\"period\") FROM {register.QuotedTotalsTableName}").Build();

    /// <summary>Whether a register has a movement stored.</summary>
    internal SqlStatement HasMovements(RegisterDefinition register) =>
        new SqlText().Append($"SELECT EXISTS (SELECT 1 FROM {register.QuotedTableName})").Build();

    /// <summary>
    /// Opens the interval after the one that starts at <paramref name="current"/>: every
    /// combination carries its balance at the start of the interval that follows, which is its
    /// balance at the start of the current one plus the movements in between. A row of zeros is
    /// carried too, so that the horizon moves on even where every balance is zero, and the rows
    /// of zeros left behind in the current interval go.
    /// </summary>
    internal SqlStatement OpenTotals(RegisterDefinition register, DateTimeOffset current, DateTimeOffset next)
    {
        var sql = new SqlText();
        var from = sql.Param(current);
        var to = sql.Param(next);
        var dimensions = register.Dimensions.Select(field => field.ColumnName).ToList();
        var sums = register.Resources.Select(field => (Alias: field.ColumnName, Expression: Sum(Signed(field), field))).ToList();
        var key = QuoteColumns(dimensions);
        var allZero = $"({string.Join(" AND ", register.Resources.Select(field => $"{field.QuotedColumnName} = 0"))})";

        sql.Append("WITH \"opened\" AS (\n    ")
            .Append($"INSERT INTO {register.QuotedTotalsTableName} ({QuoteColumns(TotalsColumns(register))})\n    SELECT {TenantValue}{to}, ")
            .Append(string.Join(", ", dimensions.Select(Naming.Quote).Concat(register.Resources.Select(field =>
                $"CAST(COALESCE(SUM({field.QuotedColumnName}), 0) AS {field.SqlType}) AS {field.QuotedColumnName}"))))
            .Append("\n    FROM (\n        SELECT ")
            .Append(string.Join(", ", dimensions.Select(Naming.Quote).Concat(register.Resources.Select(field => field.QuotedColumnName))))
            .Append($"\n        FROM {register.QuotedTotalsTableName}\n        WHERE \"period\" = {from}")
            .Append("\n        UNION ALL\n        SELECT ").Append(string.Join(", ", GroupColumns(Grouping(null, byRecorder: false, dimensions), sums)))
            .Append($"\n        FROM {register.QuotedTableName}\n        WHERE \"period\" >= {from} AND \"period\" < {to}");
        if (dimensions.Count > 0)
        {
            sql.Append($"\n        GROUP BY {key}");
        }

        sql.Append("\n    ) \"united\"");
        if (dimensions.Count > 0)
        {
            sql.Append($"\n    GROUP BY {key}\n    ORDER BY {key}");
        }

        sql.Append($"\n    ON CONFLICT ({QuoteColumns(TotalsKey(register))}) DO NOTHING\n    RETURNING 1\n)\n")
            .Append($"DELETE FROM {register.QuotedTotalsTableName}\nWHERE \"period\" = {from} AND ").Append(allZero);
        return sql.Build();
    }

    /// <summary>
    /// Corrects the totals of a register by what a write changed. The row of an interval gets
    /// the difference added; a combination without a row gets one with the difference, as its
    /// balance before the write was zero.
    /// </summary>
    internal SqlStatement InsertTotals(RegisterDefinition register, IReadOnlyList<TotalsRowChange> rows)
    {
        var sql = new SqlText();
        var values = new List<string>(rows.Count);
        foreach (var row in rows)
        {
            var cells = new List<string>();
            if (_tenancy is not null)
            {
                cells.Add(_tenancy.Value);
            }

            cells.Add(sql.Param(row.Period));
            cells.AddRange(row.Dimensions.Select(sql.Param));
            cells.AddRange(row.Deltas.Select(sql.Param));
            values.Add($"    ({string.Join(", ", cells)})");
        }

        return sql.Append($"INSERT INTO {register.QuotedTotalsTableName} AS \"totals\" ({QuoteColumns(TotalsColumns(register))})\nVALUES\n")
            .Append(string.Join(",\n", values))
            .Append($"\nON CONFLICT ({QuoteColumns(TotalsKey(register))}) DO UPDATE SET {string.Join(", ", TotalsUpdate(register))}")
            .Build();
    }

    /// <summary>Adds the resources of a proposed row to the ones of the row that is stored.</summary>
    private static IEnumerable<string> TotalsUpdate(RegisterDefinition register) =>
        register.Resources.Select(field =>
            $"{field.QuotedColumnName} = \"totals\".{field.QuotedColumnName} + EXCLUDED.{field.QuotedColumnName}");

    /// <summary>
    /// Deletes the rows a write brought to zero in the intervals before the horizon. The row of
    /// the latest interval stays: it keeps the horizon where it is when every balance is zero.
    /// </summary>
    internal SqlStatement DeleteZeroTotals(RegisterDefinition register, IReadOnlyList<TotalsRowChange> rows, DateTimeOffset horizon)
    {
        var sql = new SqlText();
        var keys = new List<string>(rows.Count);
        foreach (var row in rows)
        {
            var cells = new List<string> { sql.Param(row.Period) };
            cells.AddRange(row.Dimensions.Select(sql.Param));
            keys.Add($"({string.Join(", ", cells)})");
        }

        // The policy of the table leaves no row of another tenant visible, so the key needs no tenant here.
        var key = QuoteColumns(["period", .. register.Dimensions.Select(field => field.ColumnName)]);
        var allZero = string.Join(" AND ", register.Resources.Select(field => $"{field.QuotedColumnName} = 0"));
        return sql.Append($"DELETE FROM {register.QuotedTotalsTableName}\nWHERE ({key}) IN ({string.Join(", ", keys)})")
            .Append($" AND \"period\" < {sql.Param(horizon)} AND ({allZero})")
            .Build();
    }

    /// <summary>Deletes the totals of a register from the start of an interval on.</summary>
    internal SqlStatement DeleteTotals(RegisterDefinition register, DateTimeOffset from)
    {
        var sql = new SqlText();
        return sql.Append($"DELETE FROM {register.QuotedTotalsTableName} WHERE \"period\" >= {sql.Param(from)}").Build();
    }

    /// <summary>
    /// Builds the totals of a register from its movements: the balance of every combination of
    /// dimensions at the start of every interval from <paramref name="from"/> to
    /// <paramref name="horizon"/>, where it is not zero. A combination carries its balance
    /// through the intervals without movements, to the next interval with movements or to the
    /// horizon. In the horizon every row stays, zero or not: a row of zeros keeps the horizon
    /// where it is when every balance is zero.
    /// </summary>
    internal SqlStatement BuildTotals(RegisterDefinition register, DateTimeOffset from, DateTimeOffset horizon)
    {
        var sql = new SqlText();
        var periodicity = register.TotalsPeriodicity!.Value;
        var timeZone = sql.Param(_timeZoneId);
        var zone = _zone();

        // The beginning of time cannot be rounded in a zone east of Greenwich; as a bound it needs no rounding.
        var begin = sql.ParamLocal(from == DateTimeOffset.MinValue ? from.DateTime : RegisterPeriod.Bucket(periodicity, from, zone));
        var end = sql.ParamLocal(RegisterPeriod.Bucket(periodicity, horizon, zone));
        var dimensions = register.Dimensions.Select(field => field.ColumnName).ToList();
        var key = QuoteColumns(dimensions);
        var partition = dimensions.Count == 0 ? string.Empty : $"PARTITION BY {key} ";
        var grouping = Grouping(Bucket(periodicity), byRecorder: false, dimensions);
        var sums = register.Resources.Select(field => (Alias: field.ColumnName, Expression: Sum(Signed(field), field))).ToList();
        var balanceNames = register.Resources.Select(field => field.ColumnName + "_balance").ToList();
        var balances = balanceNames.Select(Naming.Quote).ToList();

        var running = new List<string> { "\"bucket_local\"" };
        running.AddRange(dimensions.Select(Naming.Quote));
        running.AddRange(register.Resources.Select(field => field.QuotedColumnName));
        running.AddRange(register.Resources.Select(field =>
            $"CAST(COALESCE(SUM({field.QuotedColumnName}) OVER \"balance\", 0) AS {field.SqlType}) AS {Naming.Quote(field.ColumnName + "_balance")}"));
        running.Add($"LEAD(\"bucket_local\") OVER ({partition}ORDER BY \"bucket_local\") AS \"next_local\"");

        var carried = new List<string> { "\"i\".\"bucket_local\"" };
        carried.AddRange(dimensions.Select(column => $"\"r\".{Naming.Quote(column)}"));
        carried.AddRange(register.Resources.Select(field =>
            $"\"r\".{Naming.Quote(field.ColumnName + "_balance")} + \"r\".{field.QuotedColumnName}"));

        var result = new List<string>();
        if (_tenancy is not null)
        {
            result.Add(_tenancy.Value);
        }

        result.Add("\"bucket_local\" AT TIME ZONE " + timeZone);
        result.AddRange(dimensions.Select(Naming.Quote));
        result.AddRange(balances);

        // The starts of the intervals from the first movement on, found by the day: a date of each day of
        // an interval falls into its start, whatever the length of the interval.
        sql.Append("WITH \"intervals\" AS (\n    SELECT DISTINCT ").Append(grouping[0].Expression).Append(" AS \"bucket_local\"\n    FROM generate_series(")
            .Append($"GREATEST({begin}, date_trunc('day', (SELECT MIN(\"period\") FROM {register.QuotedTableName}) AT TIME ZONE {timeZone})), {end}, INTERVAL '1 day'")
            .Append(") AS \"day\"(\"local\")\n),\n\"src\" AS (\n    SELECT ")
            .Append(string.Join(", ", SourceColumns(register, byRecorder: false, timeZone)))
            .Append($"\n    FROM {register.QuotedTableName}\n),\n\"movements\" AS (\n    SELECT ")
            .Append(string.Join(", ", GroupColumns(grouping, sums)))
            .Append($"\n    FROM \"src\"\n    GROUP BY {string.Join(", ", grouping.Select(group => group.Expression))}")
            .Append("\n),\n\"running\" AS (\n    SELECT ").Append(string.Join(",\n        ", running))
            .Append($"\n    FROM \"movements\"\n    WINDOW \"balance\" AS ({partition}ORDER BY \"bucket_local\" ROWS BETWEEN UNBOUNDED PRECEDING AND 1 PRECEDING)")
            .Append("\n),\n\"rows\" AS (\n    SELECT \"bucket_local\", ").Append(string.Join(", ", dimensions.Select(Naming.Quote).Concat(balances)))
            .Append($"\n    FROM \"running\"\n    WHERE \"bucket_local\" >= {begin} AND \"bucket_local\" <= {end}")
            .Append("\n    UNION ALL\n    SELECT ").Append(string.Join(", ", carried))
            .Append("\n    FROM \"running\" \"r\"\n    JOIN \"intervals\" \"i\" ON \"i\".\"bucket_local\" > \"r\".\"bucket_local\"")
            .Append(" AND (\"i\".\"bucket_local\" < \"r\".\"next_local\" OR \"r\".\"next_local\" IS NULL)")
            .Append($"\n)\nINSERT INTO {register.QuotedTotalsTableName} AS \"totals\" ({QuoteColumns(TotalsColumns(register))})\nSELECT ")
            .Append(string.Join(", ", result))
            .Append($"\nFROM \"rows\"\nWHERE ").Append(AllZero(balanceNames)).Append($" OR \"bucket_local\" = {end}")
            .Append($"\nON CONFLICT ({QuoteColumns(TotalsKey(register))}) DO UPDATE SET {string.Join(", ", TotalsUpdate(register))}");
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
    private static string Bucket(TurnoverPeriodicity periodicity) =>
        periodicity == TurnoverPeriodicity.Record ? "\"local\"" : Bucket(PeriodicityOf(periodicity));

    private static string Bucket(RegisterPeriodicity periodicity) => periodicity switch
    {
        RegisterPeriodicity.Second => "date_trunc('second', \"local\")",
        RegisterPeriodicity.Day => "date_trunc('day', \"local\")",
        RegisterPeriodicity.Week => "date_trunc('week', \"local\")",
        RegisterPeriodicity.Decade => "date_trunc('month', \"local\") + LEAST((EXTRACT(DAY FROM \"local\")::int - 1) / 10, 2) * INTERVAL '10 days'",
        RegisterPeriodicity.Month => "date_trunc('month', \"local\")",
        RegisterPeriodicity.Quarter => "date_trunc('quarter', \"local\")",
        RegisterPeriodicity.HalfYear => "date_trunc('year', \"local\") + ((EXTRACT(MONTH FROM \"local\")::int - 1) / 6) * INTERVAL '6 months'",
        RegisterPeriodicity.Year => "date_trunc('year', \"local\")",
        _ => throw new ArgumentOutOfRangeException(nameof(periodicity), periodicity, "A totals table has no such periodicity."),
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

    /// <summary>
    /// Appends a condition over the columns of a virtual table after the WHERE that leaves out
    /// the rows where every value is zero: what a row is asked to match comes last.
    /// </summary>
    private static void AppendHaving(
        SqlText sql,
        RegisterDefinition register,
        RegisterDefinition? row,
        List<(string Column, string Expression)> columns,
        string of,
        LambdaExpression? having)
    {
        if (having is not null)
        {
            sql.Append(" AND ");
            FilterTranslator.AppendOverColumns(sql, register, row, columns, of, having);
        }
    }

    /// <summary>
    /// The dimensions a virtual table groups by: those its grouping names, or all the dimensions
    /// of the register when there is none.
    /// </summary>
    private static IReadOnlyList<RegisterField> Grouped(RegisterDefinition register, LambdaExpression? grouping) =>
        grouping is null ? register.Dimensions : FilterTranslator.Dimensions(register, grouping);

    /// <summary>
    /// The item of a SELECT list for a column of a virtual table: the column itself, or the
    /// expression that calculates it, with the column as its alias.
    /// </summary>
    private static string SelectItem((string Column, string Expression) column) =>
        column.Expression == Naming.Quote(column.Column) ? column.Expression : $"{column.Expression} AS \"{column.Column}\"";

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
}
