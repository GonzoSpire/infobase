# Infobase

[![CI](https://github.com/GonzoSpire/infobase/actions/workflows/ci.yml/badge.svg)](https://github.com/GonzoSpire/infobase/actions/workflows/ci.yml)
[![NuGet](https://img.shields.io/nuget/v/Infobase.svg)](https://www.nuget.org/packages/Infobase)
[![License: MIT](https://img.shields.io/badge/License-MIT-yellow.svg)](LICENSE)

Infobase is the kernel of a business application on .NET and PostgreSQL, with the semantics of 1C:Enterprise. In 1C:Enterprise an infobase is the data of an application together with the description of its objects; this library is what holds both for a .NET application.

Today it holds the registers: dimensions, resources, recorders, record sets and the virtual tables — slices, balances and turnovers — and the totals tables of the balance registers. Catalogs and documents are on the [roadmap](#roadmap), and nothing of them is in the code yet. The library builds the SQL itself on top of Npgsql; EF Core and Dapper are not needed.

This project is not affiliated with, sponsored by or endorsed by the company behind 1C:Enterprise. "1С" and "1С:Предприятие" are trademarks of their owner and are mentioned here only to describe the semantics.

## Status

The first public version, 0.1.0. It holds the registers and nothing else yet: catalogs and documents are planned, and no code speaks of them. Everything the version has is implemented and covered by tests against a real PostgreSQL 18 with Npgsql 10 and 11. What is missing relative to the 1C:Enterprise platform is listed in [Differences from 1C](#differences-from-1c).

- Information registers: periodic and not, with independent write mode and subordinate to a recorder; the virtual tables SliceLast and SliceFirst.
- Accumulation registers: balance and turnover; the virtual tables Balance, Turnovers and BalanceAndTurnovers.
- Totals: a balance register keeps the balance of every combination per interval, a write corrects them by its difference, and `RecalculateTotalsAsync` builds them.
- Record sets: replacing by key, replacing the records of a recorder, deleting by the filter of the set, transactions.
- Conditions of the virtual tables are typed lambdas that become SQL with parameters: over the records before they are summed, and over the rows after it. A virtual table groups by all the dimensions, or by those a grouping names.
- Schema: a creation script and `EnsureCreated`.

## Install

.NET 10 and PostgreSQL. The package depends on Npgsql 10.0.3 or later.

```bash
dotnet add package Infobase --version 0.1.0
```

## Quick Start

A register is a record class with attributes: dimensions form the key of a record, resources are what gets summed, requisites are the other data of a record (an attribute in the English interface of 1C).

```csharp
using Infobase;
using Infobase.Registers;

// An information register: a price holds for a day, and anyone may write it.
[InformationRegister("prices", Periodicity = RegisterPeriodicity.Day)]
public sealed class Price : InformationRecord
{
    [Dimension] public Guid Nomenclature { get; set; }
    [Dimension] public Guid PriceType { get; set; }
    [Resource] public decimal Value { get; set; }
    [Requisite] public string? Note { get; set; }
}

// An accumulation register of the balance kind: its movements are written by documents.
[AccumulationRegister("stock")]
public sealed class StockMovement : AccumulationRecord
{
    [Dimension] public Guid Warehouse { get; set; }
    [Dimension] public Guid Nomenclature { get; set; }
    [Resource] public decimal Quantity { get; set; }
    [Resource] public decimal Amount { get; set; }
}
```

The store is one object for the whole application. A session is a connection through which records are written and read.

```csharp
await using var store = new InfobaseStore(options => options
    .WithConnectionString(connectionString)
    .Register<Price>()
    .Register<StockMovement>());

await store.EnsureCreatedAsync();   // the schema reg and its tables, where they do not exist yet
await using var session = await store.OpenSessionAsync();
```

Records are written as a record set, as in 1C. Writing the set of a recorder again replaces its earlier records.

```csharp
await session.WriteAsync(new RegisterSet<StockMovement>
{
    Recorder = receiptDocumentId,
    Period = receiptDate,
    Records =
    {
        new StockMovement { Movement = MovementType.Income, Warehouse = warehouse, Nomenclature = lens, Quantity = 10m, Amount = 100m },
        new StockMovement { Movement = MovementType.Income, Warehouse = warehouse, Nomenclature = frame, Quantity = 1m, Amount = 7m },
    },
});
```

Records are read through the virtual tables. A condition is a lambda over the fields of the record.

```csharp
// A date without time is the start of that day, as in 1C.
var stock = await session.BalanceAsync<StockMovement>(day, x => x.Warehouse == warehouse);

// The latest prices.
var prices = await session.SliceLastAsync<Price>(date, x => x.PriceType == retail);

// The turnovers by month. The row is your own class; its properties are filled from the columns by name.
var turnovers = await session.TurnoversAsync<StockMovement, StockTurnoverRow>(
    begin, end, TurnoverPeriodicity.Month, x => x.Warehouse == warehouse);

// The turnovers of a warehouse, every nomenclature together, where something came in.
// A grouping names the dimensions to group by; a having is a condition over the row, after it is summed.
// The same row class serves: Nomenclature has no column here and keeps its default value.
var receipts = await session.TurnoversAsync<StockMovement, StockTurnoverRow>(
    begin, end, TurnoverPeriodicity.Month,
    condition: x => x.Warehouse == warehouse,
    grouping: x => x.Warehouse,
    having: row => row.QuantityIncome > 0m);
```

```csharp
public sealed class StockTurnoverRow
{
    public DateTimeOffset Period { get; set; }
    public Guid Warehouse { get; set; }
    public Guid Nomenclature { get; set; }
    public decimal QuantityIncome { get; set; }
    public decimal QuantityExpense { get; set; }
    public decimal AmountIncome { get; set; }
    public decimal AmountExpense { get; set; }
}
```

Only the SQL is needed, for Dapper or EF Core? It is public:

```csharp
SqlStatement statement = store.Sql.Balance<StockMovement>(moment, x => x.Warehouse == warehouse);
// statement.Text and statement.Parameters
```

Supported field types: `Guid`, `string`, `bool`, `short`, `int`, `long`, `float`, `double`, `decimal`, `DateTimeOffset`, `DateTime`, `DateOnly`, and their nullable versions.

A balance register can keep totals, so that a balance is not a sum over the whole history. Build them once, when the register gets its totals; from then on every write corrects them.

```csharp
[AccumulationRegister("stock", TotalsPeriodicity = RegisterPeriodicity.Month)]
public sealed class StockMovement : AccumulationRecord { /* as above */ }

await session.RecalculateTotalsAsync<StockMovement>();
```

## Documentation

The [Wiki](https://github.com/GonzoSpire/infobase/wiki) is the reference of the registers: [how a record class is declared and checked](https://github.com/GonzoSpire/infobase/wiki/Registers), [record sets](https://github.com/GonzoSpire/infobase/wiki/Record-Sets), [every virtual table and the rows it answers](https://github.com/GonzoSpire/infobase/wiki/Virtual-Tables), [time and periodicity](https://github.com/GonzoSpire/infobase/wiki/Time-and-Periodicity), [conditions](https://github.com/GonzoSpire/infobase/wiki/Conditions), [totals](https://github.com/GonzoSpire/infobase/wiki/Totals) and [storage](https://github.com/GonzoSpire/infobase/wiki/Storage). This README stays the overview.

## Semantics

Period boundaries are read as in 1C:

- A date without time is a boundary, the start of that day. `BalanceAsync(stock, date)` answers the balance at the start of the day; the records of that day are still ahead.
- A date with time is a moment. The records with that moment are part of the slice of the last records and of the balance.
- A period of turnovers runs from its begin, included, to its end, not included.

The virtual tables:

| Table | What it answers |
|---|---|
| `SliceLastAsync`, `SliceFirstAsync` | One record per combination of dimensions: the last one before the moment, or the first one from it |
| `BalanceAsync` | The sum of the incomes minus the expenses up to the moment, per combination of dimensions; from the totals when the register keeps them |
| `TurnoversAsync` | The income and the expense (the turnover, for a turnover register) of a period: as a whole, per recorder, or per interval |
| `BalanceAndTurnoversAsync` | The balance at the start, the income, the expense, the turnover and the balance at the end of every interval |

More rules:

- Combinations of dimensions where every balance (or every turnover) is zero are left out.
- A condition applies to the records before they are aggregated, like the Condition parameter in 1C.
- A virtual table groups by all the dimensions, or by those a `grouping` names: `grouping: x => x.Warehouse`, or `grouping: x => new { x.Warehouse, x.Kind }` for several, in the order given. Only a dimension can be named. With `grouping: x => new { }` the rows are the totals of what the condition selects.
- A `having` applies to the rows after they are calculated, together with the rule about zero: `having: row => row.QuantityIncome > 0m` over the row class of `TurnoversAsync` and `BalanceAndTurnoversAsync`, `having: x => x.Quantity > 0m` over the record class of `BalanceAsync`. A property that is not a column of the table is refused when the statement is built.
- The period of a record is rounded down to the periodicity of its register: day, week from Monday, decade, month, quarter, half-year or year. An accumulation register has one period for the whole set of a recorder, exact to a second.
- Intervals and rounding are counted in the time zone of the store: the zone of the machine by default; `WithTimeZone` changes it.
- In `BalanceAndTurnoversAsync`, a combination that had a balance before the period but no movements in it gets the first interval.

## Totals

`TotalsPeriodicity` of the attribute of a balance register, from `Day` to `Year`, gives it a totals table. For every combination of dimensions, `reg.stock_totals` holds the balance at the start of every interval. `BalanceAsync` reads it instead of summing the whole history: the totals of the interval of the moment and the movements since the start of the interval.

- `RecalculateTotalsAsync<T>()` builds the totals from the movements. Run it once when a register with movements gets its totals, and when its movements were changed without the library. `from` keeps the totals of the earlier intervals. It reads every movement, so run it as a job: the writes of the register wait until it ends.
- A write corrects the totals itself, by the difference between its records and the records of the recorder it replaces. The totals are current right after a write, also one dated in the past.
- The first write after the start of an interval opens the new interval for every combination. A register that never had movements gets its totals from its first write.
- A write and a recalculation run in `ReadCommitted` alone: in a transaction of another isolation level, the write of a register with totals is refused.
- A condition over the dimensions alone is answered from the totals: it selects whole combinations. Any other condition sums the movements.
- A register that keeps totals needs numeric resources, dimensions that are never null, and a name of at most 50 characters.

Without `TotalsPeriodicity` nothing changes: no table, and a write is what it was.

## Storage

The schema `reg`, one table per register. The columns `period`, `recorder`, `line_number` and `movement` depend on the kind of the register; then come the fields by kind, the dimensions, the resources and the requisites, each in the order of their declaration. Column names are the snake_case form of the property names, and the column type is derived from the property type; both can be set in the field attribute.

| Register | Primary key |
|---|---|
| Information register with independent write mode | The period and the dimensions: the key of a record |
| Information register subordinate to a recorder, accumulation register | `recorder`, `line_number` |

Periodic registers with dimensions get an index `ix_<name>_dims` on the dimensions and the period. PostgreSQL gives an identifier 63 bytes, so keep the name of such a register to 55 characters: with a longer one the server cuts the name of the index. A register with totals gets its table `reg.<name>_totals` and an index `ix_<name>_period` on the period of its records, and refuses a name longer than 50 characters. `EnsureCreated` is safe to run again; for managed migrations take `store.Sql.CreateScript()`.

## Differences from 1C

- Totals are opt-in, per register, and only a balance register keeps them: `TotalsPeriodicity` of the attribute. There are no splitters of the totals, and the recalculation is run by the application, never by the library on its own.
- Only registers: there are no catalogs and no documents. A recorder is a `Guid`, and the application stores the document behind it itself. There is no accounting register and no calculation register either.
- A condition is a lambda over the fields of the record, and a `having` a lambda over the columns of a virtual table. There is no query language and no joins.
- A virtual table groups by all the dimensions, or by those a `grouping` names; 1C:Enterprise needs a query over the virtual table for a part of them.
- `BalanceAndTurnoversAsync` is not split by recorder: only as a whole or by intervals.
- Multi-tenancy is not built in: add the tenant id as a dimension of every register and name it in the conditions.
- The ordinary .NET runtime only: the mapping of rows and the translation of conditions rely on reflection and expression trees; NativeAOT and trimming are not supported.

## Testing

```bash
dotnet test
```

The unit tests need no database. The integration tests need a PostgreSQL server, in one of two ways:

- Docker: Testcontainers starts `postgres:18`.
- A server that already runs: set `INFOBASE_TEST_CONNECTION_STRING` (a CI service, an embedded instance). The tests create the schema `reg` in it, as they do with Testcontainers, so the server must be a disposable one.
- With neither, the integration tests are skipped.

The `NpgsqlVersion` property picks the Npgsql version for the tests, for example `dotnet test -p:NpgsqlVersion=11.0.0`.

## Project Layout

```
src/Infobase/                     the library: what every kind of object shares, and one folder per area
src/Infobase/Metadata/            the model of the store
src/Infobase/Registers/           the registers
tests/Infobase.Tests/             unit tests: the model, the SQL, the translation of conditions, the rounding of periods
tests/Infobase.IntegrationTests/  against a real PostgreSQL
```

The [Wiki](#documentation) is a repository of its own, `infobase.wiki`.

## License

[MIT](LICENSE)

## Roadmap

1. An extension for `Microsoft.Extensions.DependencyInjection`.
2. Catalogs and documents: a recorder refers to a stored document, and a document is written together with the records it puts in the registers, in one transaction.
3. Queries over the virtual tables, joined with catalogs and grouped as the application asks.
