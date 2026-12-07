using Npgsql;
using Infobase.Registers;
using Infobase.Tests.Samples;

namespace Infobase.Tests;

public sealed class SqlBuilderTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly DateTimeOffset NoonMarch15 = new(2026, 3, 15, 12, 0, 0, TimeSpan.Zero);

    private static readonly DateTimeOffset MidnightMarch15 = new(2026, 3, 15, 0, 0, 0, TimeSpan.Zero);

    private static readonly DateTimeOffset January1 = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private static readonly DateTimeOffset April1 = new(2026, 4, 1, 0, 0, 0, TimeSpan.Zero);

    private static readonly DateTimeOffset February1 = new(2026, 2, 1, 0, 0, 0, TimeSpan.Zero);

    private static readonly DateTimeOffset March1 = new(2026, 3, 1, 0, 0, 0, TimeSpan.Zero);

    private static InfobaseStore CreateStore() => new InfobaseStore(options => options
        .WithConnectionString("Host=localhost")
        .Register<Price>()
        .Register<DocumentPrice>()
        .Register<StockReserve>()
        .Register<Setting>()
        .Register<StockMovement>()
        .Register<MonthlyStockMovement>()
        .Register<TillMovement>()
        .Register<Sale>()
        .Register<DealerStockMovement>()).WithZone();

    private static InfobaseStore CreateReferenceStore() => new(options => options
        .WithConnectionString("Host=localhost")
        .Register<Discount>()
        .Catalog<Nomenclature>()
        .Catalog<Currency>());

    [Fact]
    public void The_references_that_name_no_stored_element_are_read_among_the_ids_of_the_set()
    {
        using var store = CreateReferenceStore();
        var ids = new[] { Guid.NewGuid(), Guid.NewGuid() };

        var statement = store.Sql.MissingReferences(store.Model.Get<Discount>().Dimensions[0], ids);

        Assert.Equal("""
            SELECT DISTINCT "source"."id"
            FROM unnest(@p0) AS "source" ("id")
            WHERE NOT EXISTS (SELECT 1 FROM "cat"."nomenclature" "stored" WHERE "stored"."id" = "source"."id")
            """, statement.Text);
        Assert.Equal(ids, (Guid[]?)statement.Parameters[0].Value);
    }

    [Fact]
    public void A_reference_of_a_record_goes_to_PostgreSQL_as_the_id_it_holds()
    {
        using var store = CreateReferenceStore();
        var nomenclature = new Ref<Nomenclature>(Guid.NewGuid());
        var currency = new Ref<Currency>(Guid.NewGuid());

        var statement = store.Sql.Insert(
            store.Model.Get<Discount>(),
            [new Discount { Period = NoonMarch15, Nomenclature = nomenclature, Percent = 10m, Currency = currency }],
            overwrite: true);

        Assert.Equal(new object?[] { NoonMarch15, nomenclature.Id, 10m, currency.Id }, statement.Parameters.Select(parameter => parameter.Value).ToArray());
    }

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
    public void The_balance_of_a_register_with_totals_reads_the_totals_of_the_interval_and_the_movements_since_its_start()
    {
        using var store = CreateStore();

        var statement = store.Sql.Balance<MonthlyStockMovement>(March1);

        Assert.Equal("""
            SELECT "warehouse", "nomenclature", @p0 AS "period", "quantity", "amount"
            FROM (
                SELECT "warehouse", "nomenclature", CAST(COALESCE(SUM("quantity"), 0) AS numeric) AS "quantity", CAST(COALESCE(SUM("amount"), 0) AS numeric) AS "amount"
                FROM (
                    SELECT "warehouse", "nomenclature", CAST(COALESCE(SUM(CASE WHEN "movement" = 1 THEN "quantity" ELSE -"quantity" END), 0) AS numeric) AS "quantity", CAST(COALESCE(SUM(CASE WHEN "movement" = 1 THEN "amount" ELSE -"amount" END), 0) AS numeric) AS "amount"
                    FROM "reg"."monthly_stock"
                    WHERE "period" < @p0
                    GROUP BY "warehouse", "nomenclature"
                ) "without_totals"
                WHERE NOT EXISTS (SELECT 1 FROM "reg"."monthly_stock_totals" WHERE "period" = @p1)
                GROUP BY "warehouse", "nomenclature"
                UNION ALL
                SELECT "warehouse", "nomenclature", CAST(COALESCE(SUM("quantity"), 0) AS numeric) AS "quantity", CAST(COALESCE(SUM("amount"), 0) AS numeric) AS "amount"
                FROM (
                    SELECT "warehouse", "nomenclature", "quantity", "amount"
                    FROM "reg"."monthly_stock_totals"
                    WHERE "period" = @p1
                    UNION ALL
                    SELECT "warehouse", "nomenclature", CAST(COALESCE(SUM(CASE WHEN "movement" = 1 THEN "quantity" ELSE -"quantity" END), 0) AS numeric) AS "quantity", CAST(COALESCE(SUM(CASE WHEN "movement" = 1 THEN "amount" ELSE -"amount" END), 0) AS numeric) AS "amount"
                    FROM "reg"."monthly_stock"
                    WHERE "period" >= @p1 AND "period" < @p0
                    GROUP BY "warehouse", "nomenclature"
                ) "with_totals"
                WHERE EXISTS (SELECT 1 FROM "reg"."monthly_stock_totals" WHERE "period" = @p1)
                GROUP BY "warehouse", "nomenclature"
            ) "balance"
            WHERE NOT ("quantity" = 0 AND "amount" = 0)
            """, statement.Text);
        Assert.Equal(
            new object?[] { March1, RegisterPeriod.Normalize(RegisterPeriodicity.Month, March1, store.Zone) },
            statement.Parameters.Select(parameter => parameter.Value).ToArray());
    }

    [Fact]
    public void A_moment_inside_an_interval_of_the_totals_adds_the_movements_since_its_start()
    {
        using var store = CreateStore();

        var statement = store.Sql.Balance<MonthlyStockMovement>(NoonMarch15);

        Assert.Contains("WHERE \"period\" <= @p0\n", statement.Text);
        Assert.Contains("WHERE \"period\" >= @p1 AND \"period\" <= @p0\n", statement.Text);
    }

    [Fact]
    public void A_condition_over_the_dimensions_alone_is_answered_from_the_totals()
    {
        using var store = CreateStore();
        var warehouse = Guid.NewGuid();

        var statement = store.Sql.Balance<MonthlyStockMovement>(March1, x => x.Warehouse == warehouse);

        Assert.Contains("WHERE \"period\" < @p0 AND (\"warehouse\" = @p2)", statement.Text);
        Assert.Contains("WHERE \"period\" = @p1 AND (\"warehouse\" = @p3)", statement.Text);
        Assert.Contains("WHERE \"period\" >= @p1 AND \"period\" < @p0 AND (\"warehouse\" = @p4)", statement.Text);
    }

    [Fact]
    public void A_condition_over_anything_but_the_dimensions_sums_the_movements()
    {
        using var store = CreateStore();

        var statement = store.Sql.Balance<MonthlyStockMovement>(March1, x => x.Movement == MovementType.Income);

        Assert.DoesNotContain("monthly_stock_totals", statement.Text);
        Assert.Contains("WHERE \"period\" < @p0 AND (\"movement\" = @p1)\n    GROUP BY \"warehouse\", \"nomenclature\"", statement.Text);
    }

    [Fact]
    public void A_balance_groups_by_the_dimensions_of_its_grouping()
    {
        using var store = CreateStore();

        var statement = store.Sql.Balance<StockMovement>(MidnightMarch15, grouping: x => x.Warehouse);

        Assert.Equal("""
            SELECT "warehouse", @p0 AS "period", "quantity", "amount"
            FROM (
                SELECT "warehouse", CAST(COALESCE(SUM(CASE WHEN "movement" = 1 THEN "quantity" ELSE -"quantity" END), 0) AS numeric) AS "quantity", CAST(COALESCE(SUM(CASE WHEN "movement" = 1 THEN "amount" ELSE -"amount" END), 0) AS numeric) AS "amount"
                FROM "reg"."stock"
                WHERE "period" < @p0
                GROUP BY "warehouse"
            ) "balance"
            WHERE NOT ("quantity" = 0 AND "amount" = 0)
            """, statement.Text);
    }

    [Fact]
    public void A_grouping_without_a_dimension_gives_the_totals_of_the_whole_register()
    {
        using var store = CreateStore();

        var statement = store.Sql.Balance<StockMovement>(MidnightMarch15, grouping: x => new { });

        Assert.Equal("""
            SELECT @p0 AS "period", "quantity", "amount"
            FROM (
                SELECT CAST(COALESCE(SUM(CASE WHEN "movement" = 1 THEN "quantity" ELSE -"quantity" END), 0) AS numeric) AS "quantity", CAST(COALESCE(SUM(CASE WHEN "movement" = 1 THEN "amount" ELSE -"amount" END), 0) AS numeric) AS "amount"
                FROM "reg"."stock"
                WHERE "period" < @p0
            ) "balance"
            WHERE NOT ("quantity" = 0 AND "amount" = 0)
            """, statement.Text);
    }

    [Fact]
    public void A_balance_with_totals_sums_the_totals_of_every_combination_into_its_grouping()
    {
        using var store = CreateStore();
        var warehouse = Guid.NewGuid();

        var statement = store.Sql.Balance<MonthlyStockMovement>(March1, x => x.Warehouse == warehouse, grouping: x => x.Warehouse);

        Assert.DoesNotContain("nomenclature", statement.Text);
        Assert.Contains("SELECT \"warehouse\", \"quantity\", \"amount\"\n        FROM \"reg\".\"monthly_stock_totals\"\n        WHERE \"period\" = @p1 AND (\"warehouse\" = @p3)", statement.Text);
        Assert.Contains("GROUP BY \"warehouse\"\n", statement.Text);
    }

    [Fact]
    public void A_condition_over_the_columns_of_a_balance_comes_after_the_rows_where_every_balance_is_zero()
    {
        using var store = CreateStore();

        var positive = store.Sql.Balance<StockMovement>(MidnightMarch15, having: x => x.Quantity > 0m);
        var later = store.Sql.Balance<StockMovement>(MidnightMarch15, having: x => x.Period >= NoonMarch15);

        Assert.Contains("""
            ) "balance"
            WHERE NOT ("quantity" = 0 AND "amount" = 0) AND ("quantity" > @p1)
            """, positive.Text);
        Assert.Equal(new object?[] { MidnightMarch15, 0m }, positive.Parameters.Select(parameter => parameter.Value).ToArray());

        // The period of a balance is the moment itself.
        Assert.Contains("WHERE NOT (\"quantity\" = 0 AND \"amount\" = 0) AND (@p0 >= @p1)", later.Text);
    }

    [Fact]
    public void A_condition_over_the_columns_names_the_columns_of_the_balance_alone()
    {
        using var store = CreateStore();

        Assert.Equal(
            "'Movement' is not a column of the balance of the register 'stock': its columns are 'warehouse', 'nomenclature', 'period', 'quantity', 'amount'.",
            Assert.Throws<NotSupportedException>(() => store.Sql.Balance<StockMovement>(MidnightMarch15, having: x => x.Movement == MovementType.Income)).Message);
    }

    [Fact]
    public void A_condition_over_the_columns_names_a_column_through_the_register_of_a_record_and_by_the_name_of_a_row()
    {
        using var store = CreateStore();

        // A record class names the column of its field, whatever its property is called. The register keeps totals, so the condition comes after the start of their interval.
        var balance = store.Sql.Balance<DealerStockMovement>(MidnightMarch15, grouping: x => x.Warehouse, having: x => x.Quantity > 0m);

        Assert.Contains("SELECT \"dealer\", @p0 AS \"period\", \"qty\"\n", balance.Text);
        Assert.Contains("WHERE NOT (\"qty\" = 0) AND (\"qty\" > @p2)", balance.Text);

        // A row class names the column of its name, which is the column of the resource.
        var turnovers = store.Sql.Turnovers<DealerStockMovement, DealerTurnoverRow>(January1, April1, having: row => row.QtyIncome > 0m);

        Assert.Contains("WHERE NOT (\"qty_income\" = 0 AND \"qty_expense\" = 0) AND (\"qty_income\" > @p3)", turnovers.Text);
        Assert.Equal(
            "'QuantityIncome' is not a column of the turnovers of the register 'dealer_stock': its columns are 'dealer', 'goods', 'qty_income', 'qty_expense'.",
            Assert.Throws<NotSupportedException>(() => store.Sql.Turnovers<DealerStockMovement, StockTurnoverRow>(January1, April1, having: row => row.QuantityIncome > 0m)).Message);
    }

    [Fact]
    public void Balances_and_turnovers_of_a_register_with_totals_open_with_the_totals()
    {
        using var store = CreateStore();

        var statement = store.Sql.BalanceAndTurnovers<MonthlyStockMovement, StockFlowRow>(February1, April1, TurnoverPeriodicity.Month);

        Assert.Contains("""
            "opening" AS (
                SELECT "warehouse", "nomenclature", "quantity" AS "quantity_opening", "amount" AS "amount_opening"
                FROM (
                    SELECT "warehouse", "nomenclature", CAST(COALESCE(SUM("quantity"), 0) AS numeric) AS "quantity", CAST(COALESCE(SUM("amount"), 0) AS numeric) AS "amount"
                    FROM (
                        SELECT "warehouse", "nomenclature", CAST(COALESCE(SUM(CASE WHEN "movement" = 1 THEN "quantity" ELSE -"quantity" END), 0) AS numeric) AS "quantity", CAST(COALESCE(SUM(CASE WHEN "movement" = 1 THEN "amount" ELSE -"amount" END), 0) AS numeric) AS "amount"
                        FROM "reg"."monthly_stock"
                        WHERE "period" < @p1
                        GROUP BY "warehouse", "nomenclature"
                    ) "without_totals"
            """, statement.Text);
        Assert.Contains(") \"balance\"\n),\n\"united\" AS (", statement.Text);
    }

    [Fact]
    public void A_write_of_a_register_with_totals_locks_their_table_and_reads_their_horizon()
    {
        using var store = CreateStore();
        var register = store.Model.Get<MonthlyStockMovement>();

        Assert.Equal("LOCK TABLE \"reg\".\"monthly_stock_totals\" IN ROW EXCLUSIVE MODE", store.Sql.LockTotalsForWrite(register).Text);
        Assert.Equal("LOCK TABLE \"reg\".\"monthly_stock_totals\" IN EXCLUSIVE MODE", store.Sql.LockTotals(register).Text);
        Assert.Equal("SELECT MAX(\"period\") FROM \"reg\".\"monthly_stock_totals\"", store.Sql.TotalsHorizon(register).Text);
    }

    [Fact]
    public void The_first_write_after_an_interval_brings_every_combination_over_to_the_next()
    {
        using var store = CreateStore();
        var register = store.Model.Get<MonthlyStockMovement>();

        var statement = store.Sql.OpenTotals(register, February1, March1);

        Assert.Equal("""
            WITH "opened" AS (
                INSERT INTO "reg"."monthly_stock_totals" ("period", "warehouse", "nomenclature", "quantity", "amount")
                SELECT @p1, "warehouse", "nomenclature", CAST(COALESCE(SUM("quantity"), 0) AS numeric) AS "quantity", CAST(COALESCE(SUM("amount"), 0) AS numeric) AS "amount"
                FROM (
                    SELECT "warehouse", "nomenclature", "quantity", "amount"
                    FROM "reg"."monthly_stock_totals"
                    WHERE "period" = @p0
                    UNION ALL
                    SELECT "warehouse", "nomenclature", CAST(COALESCE(SUM(CASE WHEN "movement" = 1 THEN "quantity" ELSE -"quantity" END), 0) AS numeric) AS "quantity", CAST(COALESCE(SUM(CASE WHEN "movement" = 1 THEN "amount" ELSE -"amount" END), 0) AS numeric) AS "amount"
                    FROM "reg"."monthly_stock"
                    WHERE "period" >= @p0 AND "period" < @p1
                    GROUP BY "warehouse", "nomenclature"
                ) "united"
                GROUP BY "warehouse", "nomenclature"
                ORDER BY "warehouse", "nomenclature"
                ON CONFLICT ("period", "warehouse", "nomenclature") DO NOTHING
                RETURNING 1
            )
            DELETE FROM "reg"."monthly_stock_totals"
            WHERE "period" = @p0 AND ("quantity" = 0 AND "amount" = 0)
            """, statement.Text);
        Assert.Equal(new object?[] { February1, March1 }, statement.Parameters.Select(parameter => parameter.Value).ToArray());
    }

    [Fact]
    public void A_write_adds_its_difference_to_the_totals_of_every_interval_after_the_change()
    {
        using var store = CreateStore();
        var register = store.Model.Get<MonthlyStockMovement>();
        var east = Guid.NewGuid();
        var lenses = Guid.NewGuid();
        var frames = Guid.NewGuid();
        TotalsRowChange[] rows =
        [
            new(February1, [east, lenses], [10m, 100m]),
            new(March1, [east, frames], [-3m, 0m]),
        ];

        var statement = store.Sql.InsertTotals(register, rows);

        Assert.Equal($"""
            INSERT INTO "reg"."monthly_stock_totals" AS "totals" ("period", "warehouse", "nomenclature", "quantity", "amount")
            VALUES
                (@p0, @p1, @p2, @p3, @p4),
                (@p5, @p6, @p7, @p8, @p9)
            ON CONFLICT ("period", "warehouse", "nomenclature") DO UPDATE SET "quantity" = "totals"."quantity" + EXCLUDED."quantity", "amount" = "totals"."amount" + EXCLUDED."amount"
            """, statement.Text);
        Assert.Equal(new object?[] { February1, east, lenses, 10m, 100m, March1, east, frames, -3m, 0m }, statement.Parameters.Select(parameter => parameter.Value).ToArray());

        // What a write brings to zero goes, but for the row of the latest interval, which keeps the horizon.
        Assert.Equal("""
            DELETE FROM "reg"."monthly_stock_totals"
            WHERE ("period", "warehouse", "nomenclature") IN ((@p0, @p1, @p2), (@p3, @p4, @p5)) AND "period" < @p6 AND ("quantity" = 0 AND "amount" = 0)
            """, store.Sql.DeleteZeroTotals(register, rows, April1).Text);
    }

    [Fact]
    public void The_totals_of_a_register_without_dimensions_have_the_period_for_their_whole_key()
    {
        using var store = CreateStore();
        var register = store.Model.Get<TillMovement>();
        TotalsRowChange[] rows = [new(March1, [], [5m])];

        Assert.Equal("""
            INSERT INTO "reg"."till_totals" AS "totals" ("period", "amount")
            VALUES
                (@p0, @p1)
            ON CONFLICT ("period") DO UPDATE SET "amount" = "totals"."amount" + EXCLUDED."amount"
            """, store.Sql.InsertTotals(register, rows).Text);
        Assert.Equal("""
            DELETE FROM "reg"."till_totals"
            WHERE ("period") IN ((@p0)) AND "period" < @p1 AND ("amount" = 0)
            """, store.Sql.DeleteZeroTotals(register, rows, April1).Text);

        var balance = store.Sql.Balance<TillMovement>(March1);

        Assert.Contains("SELECT @p0 AS \"period\", \"amount\"", balance.Text);
        Assert.DoesNotContain("GROUP BY", balance.Text);
    }

    [Fact]
    public void A_recalculation_rebuilds_the_totals_from_an_interval_to_the_horizon()
    {
        using var store = CreateStore();
        var register = store.Model.Get<MonthlyStockMovement>();

        Assert.Equal("DELETE FROM \"reg\".\"monthly_stock_totals\" WHERE \"period\" >= @p0", store.Sql.DeleteTotals(register, February1).Text);

        var statement = store.Sql.BuildTotals(register, February1, April1);
        Assert.Equal("""
            WITH "intervals" AS (
                SELECT DISTINCT date_trunc('month', "local") AS "bucket_local"
                FROM generate_series(GREATEST(@p1, date_trunc('day', (SELECT MIN("period") FROM "reg"."monthly_stock") AT TIME ZONE @p0)), @p2, INTERVAL '1 day') AS "day"("local")
            ),
            "src" AS (
                SELECT "period" AT TIME ZONE @p0 AS "local", "warehouse", "nomenclature", "movement", "quantity", "amount"
                FROM "reg"."monthly_stock"
            ),
            "movements" AS (
                SELECT date_trunc('month', "local") AS "bucket_local", "warehouse", "nomenclature", CAST(COALESCE(SUM(CASE WHEN "movement" = 1 THEN "quantity" ELSE -"quantity" END), 0) AS numeric) AS "quantity", CAST(COALESCE(SUM(CASE WHEN "movement" = 1 THEN "amount" ELSE -"amount" END), 0) AS numeric) AS "amount"
                FROM "src"
                GROUP BY date_trunc('month', "local"), "warehouse", "nomenclature"
            ),
            "running" AS (
                SELECT "bucket_local",
                    "warehouse",
                    "nomenclature",
                    "quantity",
                    "amount",
                    CAST(COALESCE(SUM("quantity") OVER "balance", 0) AS numeric) AS "quantity_balance",
                    CAST(COALESCE(SUM("amount") OVER "balance", 0) AS numeric) AS "amount_balance",
                    LEAD("bucket_local") OVER (PARTITION BY "warehouse", "nomenclature" ORDER BY "bucket_local") AS "next_local"
                FROM "movements"
                WINDOW "balance" AS (PARTITION BY "warehouse", "nomenclature" ORDER BY "bucket_local" ROWS BETWEEN UNBOUNDED PRECEDING AND 1 PRECEDING)
            ),
            "rows" AS (
                SELECT "bucket_local", "warehouse", "nomenclature", "quantity_balance", "amount_balance"
                FROM "running"
                WHERE "bucket_local" >= @p1 AND "bucket_local" <= @p2
                UNION ALL
                SELECT "i"."bucket_local", "r"."warehouse", "r"."nomenclature", "r"."quantity_balance" + "r"."quantity", "r"."amount_balance" + "r"."amount"
                FROM "running" "r"
                JOIN "intervals" "i" ON "i"."bucket_local" > "r"."bucket_local" AND ("i"."bucket_local" < "r"."next_local" OR "r"."next_local" IS NULL)
            )
            INSERT INTO "reg"."monthly_stock_totals" AS "totals" ("period", "warehouse", "nomenclature", "quantity", "amount")
            SELECT "bucket_local" AT TIME ZONE @p0, "warehouse", "nomenclature", "quantity_balance", "amount_balance"
            FROM "rows"
            WHERE NOT ("quantity_balance" = 0 AND "amount_balance" = 0) OR "bucket_local" = @p2
            ON CONFLICT ("period", "warehouse", "nomenclature") DO UPDATE SET "quantity" = "totals"."quantity" + EXCLUDED."quantity", "amount" = "totals"."amount" + EXCLUDED."amount"
            """, statement.Text);
        Assert.Equal(
            new object?[]
            {
                IanaId(store.TimeZone),
                RegisterPeriod.Normalize(RegisterPeriodicity.Month, February1, store.Zone).DateTime,
                RegisterPeriod.Normalize(RegisterPeriodicity.Month, April1, store.Zone).DateTime,
            },
            statement.Parameters.Select(parameter => parameter.Value).ToArray());
    }

    [Fact]
    public void Turnovers_of_a_balance_register_split_by_month()
    {
        using var store = CreateStore();

        var statement = store.Sql.Turnovers<StockMovement, StockTurnoverRow>(January1, April1, TurnoverPeriodicity.Month, x => x.Warehouse == Guid.Empty);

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
    public void Turnovers_group_by_the_dimensions_of_their_grouping_in_the_order_given()
    {
        using var store = CreateStore();

        var statement = store.Sql.Turnovers<StockMovement, StockTurnoverRow>(January1, April1, grouping: x => new { x.Nomenclature, x.Warehouse });

        Assert.Equal("""
            WITH "src" AS (
                SELECT "period" AT TIME ZONE @p0 AS "local", "warehouse", "nomenclature", "movement", "quantity", "amount"
                FROM "reg"."stock"
                WHERE "period" >= @p1 AND "period" < @p2
            ),
            "movements" AS (
                SELECT "nomenclature", "warehouse", CAST(COALESCE(SUM(CASE WHEN "movement" = 1 THEN "quantity" ELSE 0 END), 0) AS numeric) AS "quantity_income", CAST(COALESCE(SUM(CASE WHEN "movement" = 2 THEN "quantity" ELSE 0 END), 0) AS numeric) AS "quantity_expense", CAST(COALESCE(SUM(CASE WHEN "movement" = 1 THEN "amount" ELSE 0 END), 0) AS numeric) AS "amount_income", CAST(COALESCE(SUM(CASE WHEN "movement" = 2 THEN "amount" ELSE 0 END), 0) AS numeric) AS "amount_expense"
                FROM "src"
                GROUP BY "nomenclature", "warehouse"
            )
            SELECT "nomenclature", "warehouse", "quantity_income", "quantity_expense", "amount_income", "amount_expense"
            FROM "movements"
            WHERE NOT ("quantity_income" = 0 AND "quantity_expense" = 0 AND "amount_income" = 0 AND "amount_expense" = 0)
            """, statement.Text);
    }

    [Fact]
    public void A_condition_over_the_columns_of_turnovers_comes_after_the_rows_where_everything_is_zero()
    {
        using var store = CreateStore();

        var statement = store.Sql.Turnovers<StockMovement, StockTurnoverRow>(January1, April1, TurnoverPeriodicity.Month, having: row => row.QuantityIncome > 0m);

        Assert.Contains("""
            FROM "movements"
            WHERE NOT ("quantity_income" = 0 AND "quantity_expense" = 0 AND "amount_income" = 0 AND "amount_expense" = 0) AND ("quantity_income" > @p3)
            """, statement.Text);
        Assert.Equal(new object?[] { January1, April1, 0m }, statement.Parameters.Skip(1).Select(parameter => parameter.Value).ToArray());
    }

    [Fact]
    public void A_dimension_outside_the_grouping_is_no_column_of_a_condition_over_it()
    {
        using var store = CreateStore();

        Assert.Equal(
            "'Nomenclature' is not a column of the turnovers of the register 'stock': its columns are 'warehouse', 'quantity_income', 'quantity_expense', 'amount_income', 'amount_expense'.",
            Assert.Throws<NotSupportedException>(() => store.Sql.Turnovers<StockMovement, StockTurnoverRow>(January1, April1, grouping: x => x.Warehouse, having: row => row.Nomenclature == Guid.Empty)).Message);
    }

    [Fact]
    public void A_condition_over_the_period_of_turnovers_compares_the_start_of_the_interval_in_the_time_zone_of_the_store()
    {
        using var store = CreateStore();

        var statement = store.Sql.Turnovers<StockMovement, StockTurnoverRow>(January1, April1, TurnoverPeriodicity.Month, having: row => row.Period >= February1);

        // The interval is a wall clock time: it is read in the time zone of the store before it is compared.
        Assert.Contains("WHERE NOT (\"quantity_income\" = 0 AND \"quantity_expense\" = 0 AND \"amount_income\" = 0 AND \"amount_expense\" = 0) AND ((\"bucket_local\" AT TIME ZONE @p0) >= @p3)", statement.Text);
        Assert.Equal(February1, statement.Parameters[3].Value);
    }

    [Fact]
    public void Turnovers_of_a_turnover_register_sum_its_resources_per_recorder()
    {
        using var store = CreateStore();

        var statement = store.Sql.Turnovers<Sale, SaleTurnoverRow>(January1, April1, TurnoverPeriodicity.Record);

        Assert.Contains("\"period\" AT TIME ZONE @p0 AS \"local\", \"recorder\", \"warehouse\", \"quantity\"", statement.Text);
        Assert.Contains("CAST(COALESCE(SUM(\"quantity\"), 0) AS numeric) AS \"quantity_turnover\"", statement.Text);
        Assert.Contains("GROUP BY \"local\", \"recorder\", \"warehouse\"", statement.Text);
        Assert.Contains("SELECT \"bucket_local\" AT TIME ZONE @p0 AS \"period\", \"recorder\", \"warehouse\", \"quantity_turnover\"", statement.Text);
        Assert.DoesNotContain("\"movement\"", statement.Text);
    }

    [Fact]
    public void Turnovers_split_by_recorder_group_by_the_dimensions_of_their_grouping()
    {
        using var store = CreateStore();
        var receipt = Guid.NewGuid();

        var grouped = store.Sql.Turnovers<StockMovement, StockByRecorderRow>(January1, April1, TurnoverPeriodicity.Record, grouping: x => x.Warehouse);
        var ofReceipt = store.Sql.Turnovers<StockMovement, StockByRecorderRow>(
            January1, April1, TurnoverPeriodicity.Record, grouping: x => x.Warehouse, having: row => row.Recorder == receipt);

        Assert.Contains("GROUP BY \"local\", \"recorder\", \"warehouse\"\n", grouped.Text);
        Assert.Contains("SELECT \"bucket_local\" AT TIME ZONE @p0 AS \"period\", \"recorder\", \"warehouse\", \"quantity_income\"", grouped.Text);

        // The recorder is a column of the rows too.
        Assert.Contains("WHERE NOT (\"quantity_income\" = 0 AND \"quantity_expense\" = 0 AND \"amount_income\" = 0 AND \"amount_expense\" = 0) AND (\"recorder\" = @p3)", ofReceipt.Text);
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

        var statement = store.Sql.Turnovers<Sale, SaleTurnoverRow>(January1, April1, periodicity);

        Assert.Contains($"{bucket} AS \"bucket_local\"", statement.Text);
        Assert.Contains($"GROUP BY {bucket}, \"warehouse\"", statement.Text);
    }

    [Fact]
    public void A_period_cannot_end_before_it_begins()
    {
        using var store = CreateStore();

        Assert.Throws<ArgumentException>(() => store.Sql.Turnovers<Sale, SaleTurnoverRow>(April1, January1));
    }

    [Fact]
    public void Balances_and_turnovers_open_every_interval_with_the_running_balance()
    {
        using var store = CreateStore();

        var statement = store.Sql.BalanceAndTurnovers<StockMovement, StockFlowRow>(January1, April1, TurnoverPeriodicity.Month);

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
    public void Balances_and_turnovers_open_the_last_hours_of_year_9999_from_the_interval_before()
    {
        using var store = new InfobaseStore(options => options
            .WithConnectionString("Host=localhost")
            .WithTimeZone(TimeZoneInfo.FindSystemTimeZoneById("Europe/Moscow"))
            .Register<StockMovement>()).WithZone();

        // At 23:00 UTC the last day of year 9999 is the first of January 10000 on the clock of UTC+3, which no DateTime holds:
        // the opening balance takes the day before, and a series of days from it holds the first one.
        var statement = store.Sql.BalanceAndTurnovers<StockMovement, StockFlowRow>(
            new DateTimeOffset(9999, 12, 31, 23, 0, 0, TimeSpan.Zero), DateTimeOffset.MaxValue, TurnoverPeriodicity.Day);

        Assert.Equal(new DateTime(9999, 12, 31, 0, 0, 0), (DateTime)statement.Parameters[3].Value!);
    }

    [Fact]
    public void Balances_and_turnovers_of_the_whole_period_open_with_the_balance_before_it()
    {
        using var store = CreateStore();

        var statement = store.Sql.BalanceAndTurnovers<StockMovement, StockFlowRow>(January1, April1);

        Assert.DoesNotContain("bucket_local", statement.Text);
        Assert.Contains("COALESCE(MAX(\"quantity_opening\") OVER (PARTITION BY \"warehouse\", \"nomenclature\" ), 0) AS \"quantity_balance_begin\"", statement.Text);
    }

    [Fact]
    public void Balances_and_turnovers_group_by_the_dimensions_of_their_grouping()
    {
        using var store = CreateStore();

        var statement = store.Sql.BalanceAndTurnovers<StockMovement, StockFlowRow>(January1, April1, TurnoverPeriodicity.Month, grouping: x => x.Warehouse);

        Assert.Contains("GROUP BY date_trunc('month', \"local\"), \"warehouse\"\n", statement.Text);
        Assert.Contains("\"opening\" AS (\n    SELECT \"warehouse\", CAST(COALESCE(SUM(CASE WHEN \"movement\" = 1 THEN \"quantity\" ELSE -\"quantity\" END), 0) AS numeric) AS \"quantity_opening\"", statement.Text);
        Assert.Contains("GROUP BY \"bucket_local\", \"warehouse\"\n", statement.Text);
        Assert.Contains("OVER (PARTITION BY \"warehouse\" ORDER BY \"bucket_local\" ROWS BETWEEN UNBOUNDED PRECEDING AND 1 PRECEDING)", statement.Text);
        Assert.Contains("SELECT \"bucket_local\" AT TIME ZONE @p0 AS \"period\", \"warehouse\", \"quantity_balance_begin\"", statement.Text);
    }

    [Fact]
    public void Balances_and_turnovers_of_a_register_with_totals_open_by_the_dimensions_of_their_grouping()
    {
        using var store = CreateStore();

        var statement = store.Sql.BalanceAndTurnovers<MonthlyStockMovement, StockFlowRow>(February1, April1, TurnoverPeriodicity.Month, grouping: x => x.Warehouse);

        Assert.Contains("\"opening\" AS (\n    SELECT \"warehouse\", \"quantity\" AS \"quantity_opening\", \"amount\" AS \"amount_opening\"\n    FROM (", statement.Text);
        Assert.Contains("FROM \"reg\".\"monthly_stock_totals\"\n            WHERE \"period\" = @p4", statement.Text);
    }

    [Fact]
    public void A_condition_over_the_turnover_of_balances_and_turnovers_repeats_its_calculation()
    {
        using var store = CreateStore();

        var statement = store.Sql.BalanceAndTurnovers<StockMovement, StockFlowRow>(January1, April1, TurnoverPeriodicity.Month,
            having: row => row.QuantityTurnover < 0m || row.Period >= February1);

        // The turnover and the period are calculated in the last SELECT alone: a condition over them repeats the calculation.
        Assert.Contains("AND (((\"quantity_income\" - \"quantity_expense\") < @p4) OR ((\"bucket_local\" AT TIME ZONE @p0) >= @p5))", statement.Text);
    }

    [Fact]
    public void Balances_and_turnovers_cannot_be_split_by_recorder()
    {
        using var store = CreateStore();

        Assert.Throws<NotSupportedException>(() => store.Sql.BalanceAndTurnovers<StockMovement, StockFlowRow>(January1, April1, TurnoverPeriodicity.Record));
    }

    [Fact]
    public void Balances_and_turnovers_of_a_turnover_register_are_rejected()
    {
        using var store = CreateStore();

        Assert.Contains("has no balances",
            Assert.Throws<InvalidOperationException>(() => store.Sql.BalanceAndTurnovers<Sale, SaleTurnoverRow>(January1, April1)).Message);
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
    public void A_register_subordinate_to_a_recorder_and_without_periodicity_has_no_slices()
    {
        using var store = CreateStore();

        Assert.Contains("has no periodicity",
            Assert.Throws<InvalidOperationException>(() => store.Sql.SliceLast<StockReserve>(NoonMarch15)).Message);
        Assert.Contains("has no periodicity",
            Assert.Throws<InvalidOperationException>(() => store.Sql.SliceFirst<StockReserve>(NoonMarch15)).Message);
    }

    [Fact]
    public void The_records_of_a_register_without_periodicity_are_ordered_by_the_recorder_the_line_and_the_dimensions()
    {
        using var store = CreateStore();
        var warehouse = Guid.NewGuid();

        var statement = store.Sql.Records<StockReserve>(x => x.Warehouse == warehouse);

        Assert.Equal("""
            SELECT "recorder", "line_number", "warehouse", "nomenclature", "quantity"
            FROM "reg"."stock_reserves"
            WHERE ("warehouse" = @p0)
            ORDER BY "recorder", "line_number", "warehouse", "nomenclature"
            """, statement.Text);
        Assert.Equal(warehouse, statement.Parameters[0].Value);
    }

    [Fact]
    public void A_set_of_a_register_without_periodicity_is_inserted_without_a_period()
    {
        using var store = CreateStore();
        var recorder = Guid.NewGuid();

        var statement = store.Sql.Insert(store.Model.Get<StockReserve>(),
            [new StockReserve { Recorder = recorder, LineNumber = 1, Warehouse = Guid.Empty, Nomenclature = Guid.Empty, Quantity = 3m }], overwrite: false);

        Assert.Equal("""
            INSERT INTO "reg"."stock_reserves" ("recorder", "line_number", "warehouse", "nomenclature", "quantity")
            VALUES
                (@p0, @p1, @p2, @p3, @p4)
            """, statement.Text);
        Assert.Equal(new object?[] { recorder, (int)1, Guid.Empty, Guid.Empty, 3m }, statement.Parameters.Select(parameter => parameter.Value).ToArray());
    }

    [Fact]
    public void A_statement_gets_its_own_copy_of_the_parameters_for_every_command()
    {
        using var store = CreateStore();
        var statement = store.Sql.Turnovers<Sale, SaleTurnoverRow>(January1, April1);
        using var connection = new NpgsqlConnection("Host=localhost");

        using var first = statement.ToCommand(connection);
        using var second = statement.ToCommand(connection);

        Assert.NotSame(first.Parameters[0], second.Parameters[0]);
        Assert.Equal(first.Parameters[0].ParameterName, second.Parameters[0].ParameterName);
    }

    [Fact]
    public void The_offsets_of_the_zone_are_read_from_PostgreSQL_at_every_instant_of_an_array()
    {
        using var store = CreateStoreAtUtc();

        var statement = store.Sql.ZoneOffsets([1, 2]);

        Assert.Equal("""
            SELECT "source"."at", CAST(EXTRACT(EPOCH FROM ((TIMESTAMPTZ 'epoch' + "source"."at" * INTERVAL '1 second') AT TIME ZONE @p0)) - EXTRACT(EPOCH FROM (TIMESTAMPTZ 'epoch' + "source"."at" * INTERVAL '1 second')) AS integer)
            FROM unnest(@p1) AS "source" ("at")
            """, statement.Text);
        Assert.Equal("UTC", statement.Parameters[0].Value);
        Assert.Equal(new long[] { 1, 2 }, (long[])statement.Parameters[1].Value!);
    }

    [Fact]
    public void The_changes_of_the_zone_are_read_from_PostgreSQL_a_step_at_a_time()
    {
        using var store = CreateStoreAtUtc();

        var statement = store.Sql.ZoneChanges(10, 100, 3);

        // The offset of the zone at an instant: its wall clock read as if it were UTC, less the instant itself.
        string Offset(string at) =>
            $"CAST(EXTRACT(EPOCH FROM ((TIMESTAMPTZ 'epoch' + {at} * INTERVAL '1 second') AT TIME ZONE @p0)) "
            + $"- EXTRACT(EPOCH FROM (TIMESTAMPTZ 'epoch' + {at} * INTERVAL '1 second')) AS integer)";

        Assert.Equal($"""
            SELECT "step"."at", LEAST("step"."at" + @p3, @p2), {Offset("\"step\".\"at\"")}, {Offset("LEAST(\"step\".\"at\" + @p3, @p2)")}
            FROM generate_series(@p1, @p2 - 1, @p3) AS "step" ("at")
            WHERE {Offset("\"step\".\"at\"")} <> {Offset("LEAST(\"step\".\"at\" + @p3, @p2)")}
            UNION ALL
            SELECT @p1, @p1, {Offset("@p1")}, {Offset("@p1")}
            ORDER BY 2
            """, statement.Text);
        Assert.Equal(new object?[] { "UTC", 10L, 100L, 3L }, statement.Parameters.Select(parameter => parameter.Value).ToArray());
    }

    [Fact]
    public void A_statement_which_rounds_a_moment_is_refused_until_the_store_reads_the_zone()
    {
        using var store = CreateStoreAtUtc();

        // A balance from the totals, the opening balance of an interval and the opening balance of a period read from the totals round a moment; nothing else in the statements of the store does.
        var refused = Assert.Throws<InvalidOperationException>(() => store.Sql.Balance<MonthlyStockMovement>(NoonMarch15));

        Assert.Equal(
            "The store has not read the rules of its time zone 'UTC' from PostgreSQL yet: a session reads them before it rounds a period, "
            + "and a statement which rounds a moment is built after ReadTimeZoneAsync.",
            refused.Message);
        Assert.Equal(refused.Message, Assert.Throws<InvalidOperationException>(
            () => store.Sql.BalanceAndTurnovers<StockMovement, StockFlowRow>(January1, April1, TurnoverPeriodicity.Month)).Message);
        Assert.Equal(refused.Message, Assert.Throws<InvalidOperationException>(
            () => store.Sql.BalanceAndTurnovers<MonthlyStockMovement, StockFlowRow>(January1, April1)).Message);
        store.Sql.Turnovers<StockMovement, StockTurnoverRow>(January1, April1);
        store.Sql.Balance<StockMovement>(NoonMarch15);
        store.Sql.BalanceAndTurnovers<StockMovement, StockFlowRow>(January1, April1);
    }

    [Fact]
    public async Task A_session_asks_for_the_rules_of_the_zone_where_its_statement_rounds_a_moment()
    {
        using var store = CreateStoreAtUtc();
        // The connection is never opened: the read of the rules fails where it is asked for, on the connection, and not on the store.
        await using var session = new InfobaseSession(new NpgsqlConnection("Host=localhost"), store);

        // The rows of the whole period of a register which keeps totals take their opening balance from them: the statement rounds a moment.
        var failure = await Assert.ThrowsAsync<InvalidOperationException>(
            () => session.BalanceAndTurnoversAsync<MonthlyStockMovement, StockFlowRow>(January1, April1, cancellationToken: Ct));

        Assert.DoesNotContain("has not read the rules of its time zone", failure.Message);
    }

    // A store at UTC, whose zone every test reads the same whatever the zone of the machine is, which never read the rules of its zone.
    private static InfobaseStore CreateStoreAtUtc() => new(options => options
        .WithConnectionString("Host=localhost")
        .WithTimeZone(TimeZoneInfo.Utc)
        .Register<Price>()
        .Register<StockMovement>()
        .Register<MonthlyStockMovement>()
        .Register<Sale>());

    // The id PostgreSQL needs: the IANA id of the zone, or the one its Windows id converts to.
    private static string? IanaId(TimeZoneInfo timeZone) =>
        timeZone.HasIanaId ? timeZone.Id : TimeZoneInfo.TryConvertWindowsIdToIanaId(timeZone.Id, out var ianaId) ? ianaId : null;
}
