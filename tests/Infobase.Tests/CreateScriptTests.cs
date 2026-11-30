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
}
