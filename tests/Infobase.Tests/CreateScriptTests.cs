using Infobase.Catalogs;
using Infobase.Registers;
using Infobase.Tests.Samples;

namespace Infobase.Tests;

public sealed class CreateScriptTests
{
    [Fact]
    public void Every_register_gets_its_table_and_its_index()
    {
        using var store = new InfobaseStore(options => options
            .WithConnectionString("Host=localhost")
            .Register<Price>()
            .Register<DocumentPrice>()
            .Register<Setting>()
            .Register<StockMovement>()
            .Register<MonthlyStockMovement>()
            .Register<Sale>()
            .Register<Rate>());

        Assert.Equal("""
            CREATE SCHEMA IF NOT EXISTS "reg";
            CREATE TABLE IF NOT EXISTS "reg"."prices" (
                "period" timestamptz NOT NULL,
                "nomenclature" uuid NOT NULL,
                "price_type" uuid NOT NULL,
                "value" numeric,
                "note" text,
                CONSTRAINT "pk_prices" PRIMARY KEY ("period", "nomenclature", "price_type")
            );
            CREATE INDEX IF NOT EXISTS "ix_prices_dims" ON "reg"."prices" ("nomenclature", "price_type", "period");
            CREATE TABLE IF NOT EXISTS "reg"."document_prices" (
                "period" timestamptz NOT NULL,
                "recorder" uuid NOT NULL,
                "line_number" integer NOT NULL,
                "nomenclature" uuid,
                "value" numeric,
                CONSTRAINT "pk_document_prices" PRIMARY KEY ("recorder", "line_number")
            );
            CREATE INDEX IF NOT EXISTS "ix_document_prices_dims" ON "reg"."document_prices" ("nomenclature", "period");
            CREATE TABLE IF NOT EXISTS "reg"."settings" (
                "key" text NOT NULL,
                "value" text,
                CONSTRAINT "pk_settings" PRIMARY KEY ("key")
            );
            CREATE TABLE IF NOT EXISTS "reg"."stock" (
                "period" timestamptz NOT NULL,
                "recorder" uuid NOT NULL,
                "line_number" integer NOT NULL,
                "movement" smallint NOT NULL,
                "warehouse" uuid,
                "nomenclature" uuid,
                "quantity" numeric,
                "amount" numeric,
                CONSTRAINT "pk_stock" PRIMARY KEY ("recorder", "line_number")
            );
            CREATE INDEX IF NOT EXISTS "ix_stock_dims" ON "reg"."stock" ("warehouse", "nomenclature", "period");
            CREATE TABLE IF NOT EXISTS "reg"."monthly_stock" (
                "period" timestamptz NOT NULL,
                "recorder" uuid NOT NULL,
                "line_number" integer NOT NULL,
                "movement" smallint NOT NULL,
                "warehouse" uuid,
                "nomenclature" uuid,
                "quantity" numeric,
                "amount" numeric,
                CONSTRAINT "pk_monthly_stock" PRIMARY KEY ("recorder", "line_number")
            );
            CREATE INDEX IF NOT EXISTS "ix_monthly_stock_dims" ON "reg"."monthly_stock" ("warehouse", "nomenclature", "period");
            CREATE TABLE IF NOT EXISTS "reg"."monthly_stock_totals" (
                "period" timestamptz NOT NULL,
                "warehouse" uuid NOT NULL,
                "nomenclature" uuid NOT NULL,
                "quantity" numeric NOT NULL,
                "amount" numeric NOT NULL,
                CONSTRAINT "pk_monthly_stock_totals" PRIMARY KEY ("period", "warehouse", "nomenclature")
            );
            CREATE INDEX IF NOT EXISTS "ix_monthly_stock_period" ON "reg"."monthly_stock" ("period");
            CREATE TABLE IF NOT EXISTS "reg"."sales" (
                "period" timestamptz NOT NULL,
                "recorder" uuid NOT NULL,
                "line_number" integer NOT NULL,
                "warehouse" uuid,
                "quantity" numeric,
                "order" uuid,
                CONSTRAINT "pk_sales" PRIMARY KEY ("recorder", "line_number")
            );
            CREATE INDEX IF NOT EXISTS "ix_sales_dims" ON "reg"."sales" ("warehouse", "period");
            CREATE TABLE IF NOT EXISTS "reg"."rates" (
                "period" timestamptz NOT NULL,
                "currency_code" text NOT NULL,
                "rate" numeric,
                CONSTRAINT "pk_rates" PRIMARY KEY ("period", "currency_code")
            );
            CREATE INDEX IF NOT EXISTS "ix_rates_dims" ON "reg"."rates" ("currency_code", "period");

            """, store.Sql.CreateScript());
    }

    [Fact]
    public void A_model_without_catalogs_has_the_script_of_its_registers_alone()
    {
        using var store = new InfobaseStore(options => options
            .WithConnectionString("Host=localhost")
            .Register<Setting>());

        Assert.DoesNotContain("cat", store.Sql.CreateScript());
    }

    [Fact]
    public void A_register_subordinate_to_a_recorder_and_without_periodicity_gets_no_column_of_period_and_no_index()
    {
        using var store = new InfobaseStore(options => options
            .WithConnectionString("Host=localhost")
            .Register<StockReserve>());

        Assert.Equal("""
            CREATE SCHEMA IF NOT EXISTS "reg";
            CREATE TABLE IF NOT EXISTS "reg"."stock_reserves" (
                "recorder" uuid NOT NULL,
                "line_number" integer NOT NULL,
                "warehouse" uuid,
                "nomenclature" uuid,
                "quantity" numeric,
                CONSTRAINT "pk_stock_reserves" PRIMARY KEY ("recorder", "line_number")
            );

            """, store.Sql.CreateScript());
    }

    [Fact]
    public void Every_catalog_gets_its_table_and_the_indexes_of_its_hierarchy_its_owner_and_its_code_series()
    {
        using var store = new InfobaseStore(options => options
            .WithConnectionString("Host=localhost")
            .Register<Setting>()
            .Catalog<Nomenclature>()
            .Catalog<Unit>()
            .Catalog<Job>()
            .Catalog<Country>()
            .Catalog<Partner>()
            .Catalog<Package>()
            .Catalog<Contract>());

        // The column of the names stands on every table, and the tables here declare no predefined element: the index of the names is theirs alone.
        Assert.Equal("""
            CREATE SCHEMA IF NOT EXISTS "reg";
            CREATE TABLE IF NOT EXISTS "reg"."settings" (
                "key" text NOT NULL,
                "value" text,
                CONSTRAINT "pk_settings" PRIMARY KEY ("key")
            );
            CREATE SCHEMA IF NOT EXISTS "cat";
            CREATE TABLE IF NOT EXISTS "cat"."nomenclature" (
                "id" uuid NOT NULL,
                "code" varchar(11),
                "description" varchar(150),
                "parent" uuid,
                "is_group" boolean NOT NULL,
                "deletion_mark" boolean NOT NULL,
                "predefined" text,
                "article" text,
                "default_unit" uuid,
                "service" boolean,
                CONSTRAINT "pk_nomenclature" PRIMARY KEY ("id")
            );
            CREATE INDEX IF NOT EXISTS "ix_nomenclature_parent" ON "cat"."nomenclature" ("parent");
            CREATE UNIQUE INDEX IF NOT EXISTS "ux_nomenclature_code" ON "cat"."nomenclature" ("code") NULLS NOT DISTINCT WHERE "code" IS NOT NULL;
            CREATE TABLE IF NOT EXISTS "cat"."units" (
                "id" uuid NOT NULL,
                "code" varchar(5),
                "description" varchar(150),
                "owner" uuid,
                "deletion_mark" boolean NOT NULL,
                "predefined" text,
                "factor" numeric,
                CONSTRAINT "pk_units" PRIMARY KEY ("id")
            );
            CREATE INDEX IF NOT EXISTS "ix_units_owner" ON "cat"."units" ("owner");
            CREATE UNIQUE INDEX IF NOT EXISTS "ux_units_code" ON "cat"."units" ("owner", "code") NULLS NOT DISTINCT;
            CREATE TABLE IF NOT EXISTS "cat"."jobs" (
                "id" uuid NOT NULL,
                "code" varchar(8),
                "description" varchar(150),
                "parent" uuid,
                "deletion_mark" boolean NOT NULL,
                "predefined" text,
                "due" date,
                CONSTRAINT "pk_jobs" PRIMARY KEY ("id")
            );
            CREATE INDEX IF NOT EXISTS "ix_jobs_parent" ON "cat"."jobs" ("parent");
            CREATE UNIQUE INDEX IF NOT EXISTS "ux_jobs_code" ON "cat"."jobs" ("parent", "code") NULLS NOT DISTINCT;
            CREATE TABLE IF NOT EXISTS "cat"."countries" (
                "id" uuid NOT NULL,
                "description" varchar(150),
                "deletion_mark" boolean NOT NULL,
                "predefined" text,
                CONSTRAINT "pk_countries" PRIMARY KEY ("id")
            );
            CREATE TABLE IF NOT EXISTS "cat"."partners" (
                "id" uuid NOT NULL,
                "code" varchar(9),
                "description" varchar(150),
                "deletion_mark" boolean NOT NULL,
                "predefined" text,
                "manager_id" uuid,
                CONSTRAINT "pk_partners" PRIMARY KEY ("id")
            );
            CREATE UNIQUE INDEX IF NOT EXISTS "ux_partners_code" ON "cat"."partners" ("code") NULLS NOT DISTINCT;
            CREATE TABLE IF NOT EXISTS "cat"."packages" (
                "id" uuid NOT NULL,
                "description" varchar(150),
                "owner" uuid,
                "deletion_mark" boolean NOT NULL,
                "predefined" text,
                "pieces" integer,
                CONSTRAINT "pk_packages" PRIMARY KEY ("id")
            );
            CREATE INDEX IF NOT EXISTS "ix_packages_owner" ON "cat"."packages" ("owner");
            CREATE TABLE IF NOT EXISTS "cat"."contracts" (
                "id" uuid NOT NULL,
                "code" varchar(7),
                "description" varchar(150),
                "parent" uuid,
                "is_group" boolean NOT NULL,
                "owner" uuid,
                "deletion_mark" boolean NOT NULL,
                "predefined" text,
                "signed" date,
                CONSTRAINT "pk_contracts" PRIMARY KEY ("id")
            );
            CREATE INDEX IF NOT EXISTS "ix_contracts_parent" ON "cat"."contracts" ("parent");
            CREATE INDEX IF NOT EXISTS "ix_contracts_owner" ON "cat"."contracts" ("owner");
            CREATE UNIQUE INDEX IF NOT EXISTS "ux_contracts_code" ON "cat"."contracts" ("owner", "code") NULLS NOT DISTINCT WHERE "code" IS NOT NULL;

            """, store.Sql.CreateScript());
    }

    [Fact]
    public void A_field_of_an_enumeration_is_a_column_of_its_underlying_integer()
    {
        using var store = new InfobaseStore(options => options
            .WithConnectionString("Host=localhost")
            .Register<EnumeratedRate>()
            .Catalog<Offer>());

        Assert.Contains("""
                "nomenclature" uuid NOT NULL,
                "kind" smallint NOT NULL,
                "value" numeric,
                CONSTRAINT "pk_enumerated_rates" PRIMARY KEY ("period", "nomenclature", "kind")
            """, store.Sql.CreateScript());
        Assert.Contains("""
                "deletion_mark" boolean NOT NULL,
                "predefined" text,
                "kind" integer,
                "delivery" smallint,
                CONSTRAINT "pk_offers" PRIMARY KEY ("id")
            """, store.Sql.CreateScript());
    }

    [Fact]
    public void Predefined_elements_add_the_index_of_their_names_to_the_script_alone()
    {
        static string Script(Type catalog) => new InfobaseStore(options => options
            .WithConnectionString("Host=localhost")
            .Catalog(catalog)).Sql.CreateScript();

        // The column stands on every table alike, and the index alone stands where a name can be: the elements themselves are written by EnsureCreatedAsync, and not by the script.
        const string index = "CREATE UNIQUE INDEX IF NOT EXISTS \"ux_currencies_predef\" ON \"cat\".\"currencies\" (\"predefined\") WHERE \"predefined\" IS NOT NULL;\n";
        Assert.Contains(index, Script(typeof(Currency)));
        Assert.Equal(Script(typeof(Currency)).Replace(index, string.Empty, StringComparison.Ordinal), Script(typeof(CodeOnlyCurrency)));
    }

    // The same catalog as the currencies of the samples, without predefined elements.
    [Catalog("currencies", CodeLength = 3)]
    private sealed class CodeOnlyCurrency : CatalogElement
    {
    }

    [Fact]
    public void Autonumbering_adds_nothing_to_the_script()
    {
        static string Script(Type catalog) => new InfobaseStore(options => options
            .WithConnectionString("Host=localhost")
            .Catalog(catalog)).Sql.CreateScript();

        // A numbered catalog keeps its numbers in its own codes: no table, no sequence and no column stands for them.
        Assert.Equal(Script(typeof(NumberlessWarehouse)), Script(typeof(Warehouse)));
    }

    [Fact]
    public void A_reference_is_a_uuid_column_with_no_index_and_the_check_adds_nothing_to_the_script()
    {
        using var plain = ReferenceStore(checkReferences: false);
        using var checking = ReferenceStore(checkReferences: true);

        var script = plain.Sql.CreateScript();

        // A reference stores the id alone: no table, no column and no index of its own.
        Assert.Contains("    \"nomenclature\" uuid NOT NULL,\n    \"percent\" numeric,\n    \"currency\" uuid,", script);
        Assert.Contains("    \"predefined\" text,\n    \"partner\" uuid,\n    \"currency\" uuid,\n    CONSTRAINT \"pk_deals\"", script);
        Assert.DoesNotContain("ix_discounts_nomenclature", script);
        Assert.DoesNotContain("ix_partner_stock_partner", script);
        Assert.DoesNotContain("ix_deals", script);
        Assert.Equal(script, checking.Sql.CreateScript());
    }

    private static InfobaseStore ReferenceStore(bool checkReferences) => new(options =>
    {
        options.WithConnectionString("Host=localhost")
            .Register<Discount>()
            .Register<PartnerStockMovement>()
            .Catalog<Nomenclature>()
            .Catalog<Currency>()
            .Catalog<Partner>()
            .Catalog<Deal>();

        if (checkReferences)
        {
            options.WithReferenceChecks();
        }
    });

    // The same catalog as the warehouse of the samples, without autonumbering.
    [Catalog("warehouses", CodeLength = 6)]
    private sealed class NumberlessWarehouse : CatalogElement
    {
    }

    private enum RateKind : short
    {
        Retail,
        Wholesale,
    }

    [InformationRegister("enumerated_rates", Periodicity = RegisterPeriodicity.Day)]
    private sealed class EnumeratedRate : InformationRecord
    {
        [Dimension]
        public Guid Nomenclature { get; set; }

        [Dimension]
        public RateKind Kind { get; set; }

        [Resource]
        public decimal Value { get; set; }
    }
}
