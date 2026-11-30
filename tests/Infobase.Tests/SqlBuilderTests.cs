using Npgsql;
using Infobase.Registers;
using Infobase.Tests.Samples;

namespace Infobase.Tests;

public sealed class SqlBuilderTests
{
    private static readonly DateTimeOffset NoonMarch15 = new(2026, 3, 15, 12, 0, 0, TimeSpan.Zero);

    private static readonly DateTimeOffset MidnightMarch15 = new(2026, 3, 15, 0, 0, 0, TimeSpan.Zero);

    private static readonly DateTimeOffset January1 = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private static readonly DateTimeOffset April1 = new(2026, 4, 1, 0, 0, 0, TimeSpan.Zero);

    private static InfobaseStore CreateStore() => new(options => options
        .WithConnectionString("Host=localhost")
        .Register<Price>()
        .Register<DocumentPrice>()
        .Register<Setting>()
        .Register<StockMovement>()
        .Register<Sale>());

    [Fact]
    public void A_moment_includes_the_records_with_the_period_equal_to_it()
    {
        using var store = CreateStore();

        var statement = store.Sql.SliceLast<Price>(RegisterMoment.At(NoonMarch15));

        Assert.Equal("""
            SELECT DISTINCT ON ("nomenclature", "price_type") "period", "nomenclature", "price_type", "value", "note"
            FROM "reg"."prices"
            WHERE "period" <= @p0
            ORDER BY "nomenclature", "price_type", "period" DESC
            """, statement.Text);
        Assert.Equal(new object?[] { NoonMarch15 }, statement.Parameters.Select(parameter => parameter.Value).ToArray());
    }

    [Fact]
    public void A_boundary_leaves_the_records_with_the_period_equal_to_it_after_it()
    {
        using var store = CreateStore();

        // A date without time is a boundary, as in 1C:Enterprise.
        var last = store.Sql.SliceLast<Price>(MidnightMarch15);
        var first = store.Sql.SliceFirst<Price>(RegisterMoment.StartOf(MidnightMarch15));

        Assert.Contains("WHERE \"period\" < @p0", last.Text);
        Assert.Contains("WHERE \"period\" >= @p0", first.Text);
        Assert.Contains("ORDER BY \"nomenclature\", \"price_type\", \"period\" ASC", first.Text);
    }

    [Fact]
    public void A_slice_of_a_register_with_a_recorder_breaks_ties_by_recorder_and_line()
    {
        using var store = CreateStore();

        var statement = store.Sql.SliceLast<DocumentPrice>(NoonMarch15);

        Assert.Equal("""
            SELECT DISTINCT ON ("nomenclature") "period", "recorder", "line_number", "nomenclature", "value"
            FROM "reg"."document_prices"
            WHERE "period" <= @p0
            ORDER BY "nomenclature", "period" DESC, "recorder" DESC NULLS LAST, "line_number" DESC
            """, statement.Text);
    }

    [Fact]
    public void A_register_without_periodicity_has_no_slices()
    {
        using var store = CreateStore();

        Assert.Contains("has no periodicity",
            Assert.Throws<InvalidOperationException>(() => store.Sql.SliceLast<Setting>(NoonMarch15)).Message);
    }

    [Fact]
    public void The_balance_sums_the_incomes_minus_the_expenses_and_skips_zero_balances()
    {
        using var store = CreateStore();

        var statement = store.Sql.Balance<StockMovement>(MidnightMarch15);

        Assert.Equal("""
            SELECT "warehouse", "nomenclature", @p0 AS "period", "quantity", "amount"
            FROM (
                SELECT "warehouse", "nomenclature", CAST(COALESCE(SUM(CASE WHEN "movement" = 1 THEN "quantity" ELSE -"quantity" END), 0) AS numeric) AS "quantity", CAST(COALESCE(SUM(CASE WHEN "movement" = 1 THEN "amount" ELSE -"amount" END), 0) AS numeric) AS "amount"
                FROM "reg"."stock"
                WHERE "period" < @p0
                GROUP BY "warehouse", "nomenclature"
            ) "balance"
            WHERE NOT ("quantity" = 0 AND "amount" = 0)
            """, statement.Text);
    }

    [Fact]
    public void A_turnover_register_has_no_balance()
    {
        using var store = CreateStore();

        Assert.Contains("has no balances",
            Assert.Throws<InvalidOperationException>(() => store.Sql.Balance<Sale>(NoonMarch15)).Message);
    }

    [Fact]
    public void Turnovers_of_a_balance_register_split_by_month()
    {
        using var store = CreateStore();

        var statement = store.Sql.Turnovers<StockMovement>(January1, April1, TurnoverPeriodicity.Month, x => x.Warehouse == Guid.Empty);

        Assert.Equal("""
            WITH "src" AS (
                SELECT "period" AT TIME ZONE @p0 AS "local", "warehouse", "nomenclature", "movement", "quantity", "amount"
                FROM "reg"."stock"
                WHERE "period" >= @p1 AND "period" < @p2 AND ("warehouse" = @p3)
            ),
            "movements" AS (
                SELECT date_trunc('month', "local") AS "bucket_local", "warehouse", "nomenclature", CAST(COALESCE(SUM(CASE WHEN "movement" = 1 THEN "quantity" ELSE 0 END), 0) AS numeric) AS "quantity_income", CAST(COALESCE(SUM(CASE WHEN "movement" = 2 THEN "quantity" ELSE 0 END), 0) AS numeric) AS "quantity_expense", CAST(COALESCE(SUM(CASE WHEN "movement" = 1 THEN "amount" ELSE 0 END), 0) AS numeric) AS "amount_income", CAST(COALESCE(SUM(CASE WHEN "movement" = 2 THEN "amount" ELSE 0 END), 0) AS numeric) AS "amount_expense"
                FROM "src"
                GROUP BY date_trunc('month', "local"), "warehouse", "nomenclature"
            )
            SELECT "bucket_local" AT TIME ZONE @p0 AS "period", "warehouse", "nomenclature", "quantity_income", "quantity_expense", "amount_income", "amount_expense"
            FROM "movements"
            WHERE NOT ("quantity_income" = 0 AND "quantity_expense" = 0 AND "amount_income" = 0 AND "amount_expense" = 0)
            """, statement.Text);
        Assert.Equal(new object?[] { January1, April1, Guid.Empty }, statement.Parameters.Skip(1).Select(parameter => parameter.Value).ToArray());
        Assert.Equal(IanaId(store.TimeZone), statement.Parameters[0].Value);
    }

    [Fact]
    public void Turnovers_of_a_turnover_register_sum_its_resources_per_recorder()
    {
        using var store = CreateStore();

        var statement = store.Sql.Turnovers<Sale>(January1, April1, TurnoverPeriodicity.Record);

        Assert.Contains("\"period\" AT TIME ZONE @p0 AS \"local\", \"recorder\", \"warehouse\", \"quantity\"", statement.Text);
        Assert.Contains("CAST(COALESCE(SUM(\"quantity\"), 0) AS numeric) AS \"quantity_turnover\"", statement.Text);
        Assert.Contains("GROUP BY \"local\", \"recorder\", \"warehouse\"", statement.Text);
        Assert.Contains("SELECT \"bucket_local\" AT TIME ZONE @p0 AS \"period\", \"recorder\", \"warehouse\", \"quantity_turnover\"", statement.Text);
        Assert.DoesNotContain("\"movement\"", statement.Text);
    }

    [Theory]
    [InlineData(TurnoverPeriodicity.Day, "date_trunc('day', \"local\")")]
    [InlineData(TurnoverPeriodicity.Week, "date_trunc('week', \"local\")")]
    [InlineData(TurnoverPeriodicity.Month, "date_trunc('month', \"local\")")]
    [InlineData(TurnoverPeriodicity.Quarter, "date_trunc('quarter', \"local\")")]
    [InlineData(TurnoverPeriodicity.Year, "date_trunc('year', \"local\")")]
    public void Turnovers_are_split_by_the_start_of_the_interval(TurnoverPeriodicity periodicity, string bucket)
    {
        using var store = CreateStore();

        var statement = store.Sql.Turnovers<Sale>(January1, April1, periodicity);

        Assert.Contains($"{bucket} AS \"bucket_local\"", statement.Text);
        Assert.Contains($"GROUP BY {bucket}, \"warehouse\"", statement.Text);
    }

    [Fact]
    public void A_period_cannot_end_before_it_begins()
    {
        using var store = CreateStore();

        Assert.Throws<ArgumentException>(() => store.Sql.Turnovers<Sale>(April1, January1));
    }

    [Fact]
    public void Balances_and_turnovers_open_every_interval_with_the_running_balance()
    {
        using var store = CreateStore();

        var statement = store.Sql.BalanceAndTurnovers<StockMovement>(January1, April1, TurnoverPeriodicity.Month);

        // The movements and the opening balances become rows of one table, keyed by interval and dimensions.
        Assert.Contains("UNION ALL", statement.Text);
        Assert.Contains("CAST(NULL AS numeric) AS \"quantity_opening\", \"quantity_income\", \"quantity_expense\"", statement.Text);
        Assert.Contains("@p3 AS \"bucket_local\", \"warehouse\", \"nomenclature\", \"quantity_opening\", CAST(NULL AS numeric) AS \"quantity_income\"", statement.Text);
        Assert.Contains("GROUP BY \"bucket_local\", \"warehouse\", \"nomenclature\"", statement.Text);
        // The balance at the start of an interval: the opening balance of the dimensions plus every earlier interval.
        Assert.Contains("COALESCE(MAX(\"quantity_opening\") OVER (PARTITION BY \"warehouse\", \"nomenclature\" ), 0) + COALESCE(SUM(\"quantity_income\" - \"quantity_expense\") OVER (PARTITION BY \"warehouse\", \"nomenclature\" ORDER BY \"bucket_local\" ROWS BETWEEN UNBOUNDED PRECEDING AND 1 PRECEDING), 0) AS \"quantity_balance_begin\"", statement.Text);
        Assert.Contains("\"quantity_balance_begin\" + \"quantity_income\" - \"quantity_expense\" AS \"quantity_balance_end\"", statement.Text);
        Assert.Contains("WHERE NOT (\"quantity_balance_begin\" = 0 AND \"quantity_income\" = 0 AND \"quantity_expense\" = 0 AND \"amount_balance_begin\" = 0 AND \"amount_income\" = 0 AND \"amount_expense\" = 0)", statement.Text);
    }

    [Fact]
    public void Balances_and_turnovers_of_the_whole_period_open_with_the_balance_before_it()
    {
        using var store = CreateStore();

        var statement = store.Sql.BalanceAndTurnovers<StockMovement>(January1, April1);

        Assert.DoesNotContain("bucket_local", statement.Text);
        Assert.Contains("COALESCE(MAX(\"quantity_opening\") OVER (PARTITION BY \"warehouse\", \"nomenclature\" ), 0) AS \"quantity_balance_begin\"", statement.Text);
    }

    [Fact]
    public void Balances_and_turnovers_cannot_be_split_by_recorder()
    {
        using var store = CreateStore();

        Assert.Throws<NotSupportedException>(() => store.Sql.BalanceAndTurnovers<StockMovement>(January1, April1, TurnoverPeriodicity.Record));
    }

    [Fact]
    public void Balances_and_turnovers_of_a_turnover_register_are_rejected()
    {
        using var store = CreateStore();

        Assert.Contains("has no balances",
            Assert.Throws<InvalidOperationException>(() => store.Sql.BalanceAndTurnovers<Sale>(January1, April1)).Message);
    }

    [Fact]
    public void An_independent_register_replaces_the_stored_record_with_the_same_key()
    {
        using var store = CreateStore();
        var nomenclature = Guid.NewGuid();
        var priceType = Guid.NewGuid();

        var statement = store.Sql.Insert(store.Model.Get<Price>(), [new Price { Period = NoonMarch15, Nomenclature = nomenclature, PriceType = priceType, Value = 5m }], overwrite: true);

        Assert.Equal($"""
            INSERT INTO "reg"."prices" ("period", "nomenclature", "price_type", "value", "note")
            VALUES
                (@p0, @p1, @p2, @p3, @p4)
            ON CONFLICT ("period", "nomenclature", "price_type") DO UPDATE SET "value" = EXCLUDED."value", "note" = EXCLUDED."note"
            """, statement.Text);
        Assert.Equal(new object?[] { NoonMarch15, nomenclature, priceType, 5m }, statement.Parameters.Take(4).Select(parameter => parameter.Value).ToArray());
        Assert.True(statement.Parameters[4].Value is DBNull);
    }

    [Fact]
    public void A_set_of_a_recorder_is_inserted_with_its_standard_fields()
    {
        using var store = CreateStore();

        var statement = store.Sql.Insert(store.Model.Get<StockMovement>(),
            [new StockMovement { Period = NoonMarch15, Recorder = Guid.Empty, LineNumber = 1, Movement = MovementType.Income, Quantity = 3m }], overwrite: false);

        Assert.Contains("INSERT INTO \"reg\".\"stock\" (\"period\", \"recorder\", \"line_number\", \"movement\", \"warehouse\", \"nomenclature\", \"quantity\", \"amount\")", statement.Text);
        Assert.DoesNotContain("ON CONFLICT", statement.Text);
        Assert.Equal((short)1, statement.Parameters[3].Value);
    }

    [Fact]
    public void A_statement_gets_its_own_copy_of_the_parameters_for_every_command()
    {
        using var store = CreateStore();
        var statement = store.Sql.Turnovers<Sale>(January1, April1);
        using var connection = new NpgsqlConnection("Host=localhost");

        using var first = statement.ToCommand(connection);
        using var second = statement.ToCommand(connection);

        Assert.NotSame(first.Parameters[0], second.Parameters[0]);
        Assert.Equal(first.Parameters[0].ParameterName, second.Parameters[0].ParameterName);
    }

    // The id PostgreSQL needs: the IANA id of the zone, or the one its Windows id converts to.
    private static string? IanaId(TimeZoneInfo timeZone) =>
        timeZone.HasIanaId ? timeZone.Id : TimeZoneInfo.TryConvertWindowsIdToIanaId(timeZone.Id, out var ianaId) ? ianaId : null;
}
