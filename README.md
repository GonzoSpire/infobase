# Infobase

[![CI](https://github.com/GonzoSpire/infobase/actions/workflows/ci.yml/badge.svg)](https://github.com/GonzoSpire/infobase/actions/workflows/ci.yml)
[![NuGet](https://img.shields.io/nuget/v/Infobase.svg)](https://www.nuget.org/packages/Infobase)
[![License: MIT](https://img.shields.io/badge/License-MIT-yellow.svg)](LICENSE)

Infobase is the kernel of a business application on .NET and PostgreSQL, with the semantics of 1C:Enterprise. In 1C:Enterprise an infobase is the data of an application together with the description of its objects; this library is what holds both for a .NET application.

Today it holds the registers — dimensions, resources, recorders, record sets and the virtual tables: slices, balances and turnovers — the catalogs, with their groups and the catalogs owned by another, the documents, posted with their movements, and queries over the elements of a catalog or over the documents of a document kind. The library builds the SQL itself on top of Npgsql; EF Core and Dapper are not needed.

This project is not affiliated with, sponsored by or endorsed by the company behind 1C:Enterprise. "1С" and "1С:Предприятие" are trademarks of their owner and are mentioned here only to describe the semantics.

## Status

The library holds the registers, the catalogs, the documents and queries over the elements of a catalog or over the documents of a document kind. Everything it has is implemented and covered by tests against a real PostgreSQL 18 with Npgsql 10 and 11. The package on nuget.org is 0.1.0; the documents, the recorders declared by a register and the references to a document came after it and reach nuget.org with the next version. What is missing relative to the 1C:Enterprise platform is listed in [Differences from 1C](#differences-from-1c).

- Information registers: periodic and not, with independent write mode and subordinate to a recorder; the virtual tables SliceLast and SliceFirst.
- Accumulation registers: balance and turnover; the virtual tables Balance, Turnovers and BalanceAndTurnovers.
- Totals: a balance register keeps the balance of every combination per interval, a write corrects them by its difference, and `RecalculateTotalsAsync` builds them.
- Record sets: replacing by key, replacing the records of a recorder, deleting by the filter of the set, transactions.
- Conditions of the virtual tables are typed lambdas that become SQL with parameters: over the records before they are summed, and over the rows after it. A virtual table groups by all the dimensions, or by those a grouping names.
- Catalogs: flat, hierarchical (groups and elements, or elements alone) and owned by another catalog; a code unique by its series; autonumbering of codes, as in 1C; predefined elements declared in the class; the deletion mark.
- Elements: inserted, updated, moved under another parent with everything under them, deleted and marked, with the parent and the owner checked by the library and the version of the row kept, as the optimistic lock of 1C does; read by id, code, description, owner, parent, hierarchy, condition and the name of a predefined element, and every tree by a condition too; the four readers that answer several rows answer a page by an offset and a limit.
- Documents: a document kind with numbers unique across it or within the day, the month, the quarter or the year of the date, numbered as in 1C; a document is posted with its movements in one transaction, posted again, unposted, marked and deleted, and a register declares the document kinds which write it.
- Queries: a query over the elements of one catalog or over the documents of one document kind composes conditions, an order and a page call by call, and answers its rows, its first row or its count. Nothing is filtered by default.
- References: a dimension of a register, a requisite of an element and a requisite of a document can be typed to a catalog or to a document kind, `Ref<TElement>`. The store can check on a write that a reference names a stored element or document, and `UsedByAsync` answers what refers to one.
- Schema: a creation script and `EnsureCreated`, which writes too the predefined elements that are absent.
- Tenants: a store can keep them. Every table starts with the tenant, which PostgreSQL fills from a setting of the transaction, and the row-level security of every table keeps the rows of tenants apart.

## Install

.NET 10 and PostgreSQL. The package depends on Npgsql 10.0.3 or later.

```bash
dotnet add package Infobase --version 0.1.0
```

## Quick Start

A register is a record class with attributes: dimensions form the key of a record, resources are what gets summed, requisites are the other data of a record (an attribute in the English interface of 1C).

```csharp
using Infobase;
using Infobase.Catalogs;
using Infobase.Documents;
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

// An accumulation register of the balance kind. A register declares in Recorders the document kinds
// whose documents write it: only a posting of one of them puts records into it.
[AccumulationRegister("stock", Recorders = [typeof(Receipt)])]
public sealed class StockMovement : AccumulationRecord
{
    [Dimension] public Guid Warehouse { get; set; }
    [Dimension] public Guid Nomenclature { get; set; }
    [Resource] public decimal Quantity { get; set; }
    [Resource] public decimal Amount { get; set; }
}

// A document kind: goods received into a warehouse. The number is a string of at most 11 characters,
// unique and numbered within the year of the date of the document, as in 1C. A date is required.
[Document("receipts", NumberLength = 11, NumberPeriodicity = NumberPeriodicity.Year)]
public sealed class Receipt : Document
{
    [Requisite] public Guid Warehouse { get; set; }
}

// A catalog in groups and elements: only a group can be a parent. The code is a string of at most 11 characters.
[Catalog("nomenclature", Hierarchy = CatalogHierarchy.GroupsAndElements, CodeLength = 11)]
public sealed class Nomenclature : CatalogElement
{
    [Requisite] public Guid DefaultUnit { get; set; }
    [Requisite] public bool Service { get; set; }
}

// A catalog owned by another: every unit has a nomenclature as its owner, codes are unique within the owner,
// and the library numbers a unit written without a code.
[Catalog("units", Owner = typeof(Nomenclature), CodeLength = 5, CodeSeries = CodeSeries.WithinOwner, Autonumbering = true)]
public sealed class Unit : CatalogElement
{
    [Requisite] public decimal Factor { get; set; }
}

// A catalog with predefined elements: declared in the class, known by the name of the property that declares them.
[Catalog("currencies", CodeLength = 3)]
public sealed class Currency : CatalogElement
{
    [Predefined] public static Currency Usd => new() { Code = "USD", Description = "US dollar" };
    [Predefined] public static Currency Eur => new() { Code = "EUR", Description = "Euro" };
}

// A reference is typed to its catalog: Ref<Nomenclature> holds the id of an element of it.
// A dimension and a requisite can be references; a resource cannot.
[InformationRegister("discounts", Periodicity = RegisterPeriodicity.Day)]
public sealed class Discount : InformationRecord
{
    [Dimension] public Ref<Nomenclature> Nomenclature { get; set; }
    [Resource] public decimal Percent { get; set; }
    [Requisite] public Ref<Currency>? Currency { get; set; }
}
```

The store is one object for the whole application. A session is a connection through which records are written and read.

```csharp
await using var store = new InfobaseStore(options => options
    .WithConnectionString(connectionString)
    .WithReferenceChecks()                     // a write is refused when a reference names no stored element or document
    .Register<Price>()
    .Register<StockMovement>()
    .Register<Discount>()
    .Catalog<Nomenclature>()
    .Catalog<Unit>()
    .Catalog<Currency>()
    .Document<Receipt>());

await store.EnsureCreatedAsync();   // the schemas reg, cat and doc, their tables and the predefined elements, where they do not exist yet
await using var session = await store.OpenSessionAsync();
```

Records are written as a record set, as in 1C. A document is posted with its record sets in one transaction, by `PostAsync`: the document and its movements are written together or not at all. The recorder of every set is the document, and a set which names no period takes the date of the document. Written without a number, the document gets the next one of the period of its date.

```csharp
var receipt = new Receipt { Date = receiptDate.AddHours(12), Warehouse = warehouse };
await session.PostAsync(new Posting(receipt)
{
    new RegisterSet<StockMovement>
    {
        Records =
        {
            new StockMovement { Movement = MovementType.Income, Warehouse = warehouse, Nomenclature = lens, Quantity = 10m, Amount = 100m },
            new StockMovement { Movement = MovementType.Income, Warehouse = warehouse, Nomenclature = frame, Quantity = 1m, Amount = 7m },
        },
    },
});
```

Posting the document again replaces its earlier movements, as writing the set of a recorder again does. A register of the kind which the posting gives no set loses the movements the document had.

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

An element of a catalog is written on its own, or in a set in one statement: a set is written as a whole, and one refused element refuses it. An element without an id gets one when it is inserted; an update writes a stored element. The library checks the parent and the owner, so nothing is written under a missing group, under a parent of another owner or to a missing owner.

```csharp
// A group needs no code in a catalog with a code; an element needs one.
var lenses = new Nomenclature { Description = "Lenses", IsGroup = true };
await session.InsertAsync(lenses);                                      // lenses.Id and lenses.Version are set
var lens = new Nomenclature { Code = "00000000001", Description = "Lens 50mm", Parent = lenses.Id };
await session.InsertAsync(lens);
await session.InsertAsync(new Unit { Code = "00001", Description = "pcs", Owner = lens.Id, Factor = 1m });

// Written without a code, a unit gets the next one of its owner, after the greatest code stored there.
var box = new Unit { Description = "Box", Owner = lens.Id, Factor = 10m };
await session.InsertAsync(box);

// A reference is checked on a write where the store checks references: this one names a stored element.
// One that names no stored element is refused, and nothing is written.
await session.WriteAsync(new RegisterSet<Discount>
{
    Records = { new Discount { Period = day, Nomenclature = lens, Percent = 10m } },
});

// What refers to an element: every register and catalog that holds its id in a reference, and how many rows.
var uses = await session.UsedByAsync<Nomenclature>(lens.Id);

// A set of elements goes in one statement, as a whole: one refused element refuses the set,
// and CatalogWriteException names each of them with its reason. A parent is stored first.
var filters = new Nomenclature { Description = "Filters", IsGroup = true };
await session.InsertAsync(filters);
var uv = new Nomenclature { Code = "00000000002", Description = "UV filter", Parent = filters.Id };
var polarizer = new Nomenclature { Code = "00000000003", Description = "Polarizer", Parent = filters.Id };
await session.InsertManyAsync(new[] { uv, polarizer });                 // the Version of both is set

// Read by code within its owner, as children of a group, as the whole tree, or by a condition.
var pcs = await session.FindByCodeAsync<Unit>("00001", owner: lens.Id);
var children = await session.SelectByParentAsync<Nomenclature>(lenses.Id);
var tree = await session.SelectInHierarchyAsync<Nomenclature>(lenses.Id, x => !x.IsGroup);
var services = await session.SelectAsync<Nomenclature>(x => x.Service);

// The same readers answer a page: at most 20 rows from the 40th, in the order of the catalog.
var page = await session.SelectAsync<Nomenclature>(offset: 40, limit: 20);

// A query composes the parts of a reader, call by call: conditions, an order and a page. Nothing is filtered by default.
var sorted = await session.Query<Unit>().Where(x => x.Owner == lens.Id).OrderByDescending(x => x.Code).Page(limit: 20).ToListAsync();
var units = await session.Query<Unit>().Where(x => x.Owner == lens.Id).CountAsync();

// An element carries the version of its row: a write sets it and every reader answers it.
// An update writes only while the row is of that version, as the optimistic lock of 1C does.
lens.Description = "Lens 50mm f/1.8";
await session.UpdateAsync(lens);

// A group moves under another one in one call, with everything under it: only the group is written.
await session.MoveAsync<Nomenclature>(filters.Id, lenses.Id, filters.Version);

// A set is updated and deleted the same way, as a whole.
uv.Description = "UV filter 62mm";
polarizer.Description = "Polarizer 72mm";
await session.UpdateManyAsync(new[] { uv, polarizer });
await session.DeleteManyAsync<Nomenclature>(new[] { (uv.Id, uv.Version), (polarizer.Id, polarizer.Version) });
await session.DeleteAsync<Nomenclature>(filters.Id);

// Mark, then delete from the leaves: the mark reaches everything under the group,
// and a delete takes only what has nothing under it, with what the element owned.
await session.SetDeletionMarkAsync<Nomenclature>(lenses.Id);
await session.DeleteAsync<Nomenclature>(lens.Id);
await session.DeleteAsync<Nomenclature>(lenses.Id);

// A predefined element is read by name. It is updated and moved like any other, and never deleted or marked for deletion.
var dollar = await session.GetPredefinedAsync<Currency>(nameof(Currency.Usd));

// A document is read as an element is, and nothing is left out by default: by its number in the period of its date,
// by a condition, by a query. What refers to a document: the records of every register which declares its kind, and every reference to it.
var posted = await session.FindByNumberAsync<Receipt>(receipt.Number!, receiptDate);
var ofTheDay = await session.SelectAsync<Receipt>(x => x.Date >= receiptDate && x.Posted);
var latest = await session.Query<Receipt>().OrderByDescending(x => x.Date).Page(limit: 20).ToListAsync();
var movements = await session.UsedByAsync<Receipt>(receipt.Id);

// An unposting takes the movements of the document from the registers and clears Posted.
// A deletion mark takes them too, as a delete takes the document with them; clearing the mark brings nothing back.
await session.UnpostAsync<Receipt>(receipt.Id, receipt.Version);
await session.SetDeletionMarkAsync<Receipt>(receipt.Id);
await session.DeleteAsync<Receipt>(receipt.Id);
```

Only the SQL is needed, for Dapper or EF Core? It is public:

```csharp
SqlStatement statement = store.Sql.Balance<StockMovement>(moment, x => x.Warehouse == warehouse);
SqlStatement byCode = session.Query<Nomenclature>().OrderBy(x => x.Code).Page(limit: 20).ToStatement();
// statement.Text and statement.Parameters
```

A statement that rounds a moment in the zone of the store, as `Balance` of a register that keeps totals and `BalanceAndTurnovers` by intervals or of a register that keeps totals do, is built after `await store.ReadTimeZoneAsync()`: a session reads the rules of the zone by itself, and the statement throws `InvalidOperationException` until the store has them.

Supported field types: `Guid`, `string`, `bool`, `short`, `int`, `long`, `float`, `double`, `decimal`, `DateTimeOffset`, `DateTime`, `DateOnly`, and their nullable versions. An enumeration is one too: it is stored as its underlying integer, so that is `short`, `int` or `long`. An enumeration cannot be a resource: a resource is summed. A reference to an element of a catalog or to a document is one too, `Ref<TElement>`, stored as a `uuid`: see [References](#references).

A balance register can keep totals, so that a balance is not a sum over the whole history. Build them once, when the register gets its totals; from then on every write corrects them.

```csharp
[AccumulationRegister("stock", TotalsPeriodicity = RegisterPeriodicity.Month)]
public sealed class StockMovement : AccumulationRecord { /* as above */ }

await session.RecalculateTotalsAsync<StockMovement>();
```

## Documentation

The [Wiki](https://github.com/GonzoSpire/infobase/wiki) is the reference of the registers, the catalogs and the documents: [how a record class is declared and checked](https://github.com/GonzoSpire/infobase/wiki/Registers), [record sets](https://github.com/GonzoSpire/infobase/wiki/Record-Sets), [every virtual table and the rows it answers](https://github.com/GonzoSpire/infobase/wiki/Virtual-Tables), [time and periodicity](https://github.com/GonzoSpire/infobase/wiki/Time-and-Periodicity), [conditions](https://github.com/GonzoSpire/infobase/wiki/Conditions), [totals](https://github.com/GonzoSpire/infobase/wiki/Totals), [catalogs: hierarchy, owners, codes and elements](https://github.com/GonzoSpire/infobase/wiki/Catalogs), [references to an element or a document](https://github.com/GonzoSpire/infobase/wiki/Catalogs#references), [queries over the elements of a catalog or the documents of a document kind](https://github.com/GonzoSpire/infobase/wiki/Queries), [documents: numbers, posting, unposting and the deletion mark](https://github.com/GonzoSpire/infobase/wiki/Documents), [storage](https://github.com/GonzoSpire/infobase/wiki/Storage) and [tenants](https://github.com/GonzoSpire/infobase/wiki/Tenants). This README stays the overview.

## Semantics

Period boundaries are read as in 1C: a date without time is a boundary, the start of that day, and the records of that day are still ahead; a date with time is a moment, and the records with that moment are part of the slice of the last records and of the balance; a period of turnovers runs from its begin, included, to its end, not included.

The virtual tables:

| Table | What it answers |
|---|---|
| `SliceLastAsync`, `SliceFirstAsync` | One record per combination of dimensions: the last one before the moment, or the first one from it |
| `BalanceAsync` | The sum of the incomes minus the expenses up to the moment, per combination of dimensions; from the totals when the register keeps them |
| `TurnoversAsync` | The income and the expense (the turnover, for a turnover register) of a period: as a whole, per recorder, or per interval |
| `BalanceAndTurnoversAsync` | The balance at the start, the income, the expense, the turnover and the balance at the end of every interval |

The period of a record is rounded down to the periodicity of its register, and intervals and rounding are counted in the time zone of the store, the zone of the machine by default; `WithTimeZone` changes it. The rules of the zone are those PostgreSQL keeps: the store reads them from the server once, by itself before the first period is rounded, and rounds in them as its SQL cuts every interval, so the two are of one mind whatever the data of .NET says of the zone. A condition applies to the records before they are aggregated, and combinations where every value is zero are left out. Every rule of the boundaries, the rounding, the time zone, the `grouping` and the `having` is on the [Time and Periodicity](https://github.com/GonzoSpire/infobase/wiki/Time-and-Periodicity) and [Conditions](https://github.com/GonzoSpire/infobase/wiki/Conditions) pages of the Wiki.

## Catalogs

A catalog is an element class marked with `[Catalog]`; its standard attributes are `Id`, `Code`, `Description`, `Parent`, `IsGroup`, `Owner` and `DeletionMark`. A catalog is flat, hierarchical (groups and elements, or elements alone) or owned by another; the code is a string, unique by its series, and `Autonumbering` gives the next code to an element written without one. `Version` is the version of the row of an element, no column of its own: an update writes only while the row is of that version, as the optimistic lock of 1C does. The parent and the owner are checked by the library inside its statements: nothing is written under a missing parent, under a parent of another owner, under the element itself or below it, or with a missing owner. Elements are inserted, updated, deleted and marked one by one, `MoveAsync` moves one with everything under it in one statement, and `InsertManyAsync`, `UpdateManyAsync` and `DeleteManyAsync` write a set as a whole: one refused element refuses the set, and `CatalogWriteException` names every refused element with its reason. Readers answer in the order of the catalog, by code, else by description, else by id, and take a condition, a page or a whole hierarchy; a query composes conditions, an order and a page call by call. The attributes, the autonumbering, the predefined elements, the deletion mark and every check and reader are on the [Catalogs](https://github.com/GonzoSpire/infobase/wiki/Catalogs) and [Queries](https://github.com/GonzoSpire/infobase/wiki/Queries) pages of the Wiki.

## Documents

A document kind is a document class marked with `[Document]`, which names its table; its standard attributes are `Id`, `Number`, `NumberPrefix`, `Date`, `Posted`, `DeletionMark` and `Version`. `NumberLength` gives it numbers, strings of at most that many characters, unique by an index of the kind; `NumberPeriodicity` makes them unique and numbered within the day, the month, the quarter or the year of the date of the document, cut in the time zone of the store. A document written without a number gets the next one of its period: the prefix of the document and a number in all the remaining digits, under a lock of the series, as the autonumbering of a catalog gives a code; a number given by hand is kept, and an update never numbers. The date is required and kept to a second.

A register declares in `Recorders` the document kinds whose documents write it: `Recorders = [typeof(Receipt)]`. Only such a register takes a set of a posting, and in a store that checks references the recorder of a record set has to name a stored document of one of the declared kinds; a register which declares none takes any id, as every register did before. The `Recorder` of a record stays a `Guid`: a document converts to its id.

`PostAsync` writes a document with the record sets of a `Posting` in one transaction and sets `Posted`: a new document is inserted as it is posted, a stored one is written as an update writes it, by its version. The recorder of every set is the document, and a set which names no period takes the `Date` of the document. Every set is checked, and its references are read, before the first statement of the write: when anything is refused nothing is written, in the transaction of the caller too. `UnpostAsync` takes the movements of the document from every register of the kind and clears `Posted`; `DeleteAsync` takes the document with them. A deletion mark takes them too and clears `Posted`, as the standard mark of 1C:Enterprise does: clearing the mark brings nothing back, the document is posted again, and a marked document is not posted. The totals of a register that keeps them follow every one of these writes.

Documents are read as the elements of a catalog are: `GetAsync`, `FindByNumberAsync(number, date)`, `SelectAsync` and `Query<T>`, in the order of the date, with nothing filtered by default; `UsedByAsync` answers the records of every register which declares the kind, and every reference to the document. A requisite of a document can be a reference, `Ref<TElement>`, to a catalog or to another document kind. The rules are on the [Documents](https://github.com/GonzoSpire/infobase/wiki/Documents) page of the Wiki.

## References

A dimension of a register, a requisite of an element and a requisite of a document can be a reference to an element of a catalog or to a document of a document kind. Its type is `Ref<TElement>`, with the element class or the document class, so the library knows which table a field names. The column is a `uuid`, as it is for a `Guid`. The catalog or the document kind must be in the store: one that is not is refused when the store is built. A resource cannot be a reference, since a resource is summed. The parent and the owner of an element, and the recorder of a set where the register declares its kinds, are not references: the library always checks the former, and checks the latter where the store checks references.

`Ref<TElement>` holds the id of the element or of the document and comes from a `Guid` or from the object: `Nomenclature = lens` stores `lens.Id`, and `Corrects = receipt` stores `receipt.Id`. The check is a setting of the store, `WithReferenceChecks()`, and it is off by default: with it on, a write is refused when a reference names an element or a document that is not stored, and nothing is written. `UsedByAsync<TElement>(id)` answers what refers to an element or to a document, with the check off too and after a delete, since the references stay; `DeleteAsync` does not look at what refers to an element, as a delete from code does not in 1C:Enterprise. The empty reference, the conditions over a reference and the sentences of a refusal are on the [References](https://github.com/GonzoSpire/infobase/wiki/Catalogs#references) part of the Catalogs page of the Wiki.

## Totals

`TotalsPeriodicity` of the attribute of a balance register, from `Day` to `Year`, gives it a totals table: for every combination of dimensions it holds the balance at the start of every interval, and `BalanceAsync` reads it instead of summing the whole history. Every write corrects the totals itself, by the difference between its records and the records of the recorder it replaces, so the totals are current right after a write, also one dated in the past. `RecalculateTotalsAsync<T>()` builds them from the movements: run it once when the register gets its totals, and when its movements were changed without the library. A write and a recalculation run in `ReadCommitted` alone. Without `TotalsPeriodicity` nothing changes: no table, and a write is what it was. The rules are on the [Totals](https://github.com/GonzoSpire/infobase/wiki/Totals) page of the Wiki.

## Storage

The schema `reg`, one table per register; the schema `cat`, one table per catalog, named after it; the schema `doc`, one table per document kind, named after it. The columns follow the fields in the order of their declaration, and the snake_case column name and the column type can be set in the field attribute. The primary key of a register is the key of a record, or `recorder` and `line_number`; of a catalog and of a document kind it is `id`. No foreign keys: the parent, the owner, the recorder of a register which declares its kinds and a reference where the store checks one are checked by the library alone. `EnsureCreated` is safe to run again; for managed migrations take `store.Sql.CreateScript()`. The columns of every table, the keys and the indexes are listed on the [Storage](https://github.com/GonzoSpire/infobase/wiki/Storage) page of the Wiki.

## Tenants

A store can keep tenants: the rows of one customer of the application are never seen or changed on behalf of another, and PostgreSQL itself enforces it. `WithTenancy()` starts every table with the column `tenant_id`, and PostgreSQL fills it from the setting `infobase.tenant_id`, which the application sets inside its transaction, with `set_config(..., true)`, before it reads or writes. A session of such a store works in the transaction of the caller and refuses to read and to write without one: without a setting the policy shows no row and the column takes no NULL. The script, the keys and the indexes, the numbering per tenant, the totals, the predefined elements and the documents with their movements under tenancy are on the [Tenants](https://github.com/GonzoSpire/infobase/wiki/Tenants) page of the Wiki.

## Differences from 1C

- Totals are opt-in, per register, and only a balance register keeps them: `TotalsPeriodicity` of the attribute. There are no splitters of the totals, and the recalculation is run by the application, never by the library on its own.
- **A document is marked in one way, and the mark always takes the movements.** `SetDeletionMarkAsync` takes the movements of the document from the registers and clears `Posted`, as [`SetDeletionMark()` and the interactive command of 1C:Enterprise](https://its.1c.ru/db/content/metod8dev/src/developers/platform/metod/applied/i8102711.htm) unpost a posted document. 1C:Enterprise can also mark a document by writing its `DeletionMark` property alone, which keeps the movements, for documents whose register records are edited by hand: there is no such way here.
- Documents stop at their core. No tabular sections, no journal of documents, no sequences and no numerators, no set of documents written in one statement. There is no operational posting: the date is written as it is given, with no shift to the moment of posting, no point of actual relevance and no refusal of a future date. `Posted` cannot be set by hand: a posting alone sets it. The numbering of documents goes by the numbers of its form alone, as the autonumbering of a code does. A register declares the document kinds which write it, and the kind behind a recorder is not stored: the recorder stays one id, and there is no composite type which names one of several, as there is none for a requisite ([#11](https://github.com/GonzoSpire/infobase/issues/11)). There is no accounting register and no calculation register either.
- A catalog has no tabular sections. A predefined element is told by the name of its declaration, not by a reference fixed in the metadata, and a declaration writes what is absent alone: it changes nothing of an element that is stored, where 1C:Enterprise can update its predefined data from the configuration. A code is a string of variable length, and there is no numeric code: the autonumbering writes a number in all the digits, and an application that gives a number by hand writes it so too. No code has a fixed length. The autonumbering counts only the codes of its own form, the prefix and a number in all the remaining digits, where 1C:Enterprise increases the right numeric part of any greatest code: a `9` given by hand is another code, not the number 9, and it does not stop `00000000009` from being given. A catalog has one owner, and the elements of a set do not refer to one another: a group is written before what goes under it.
- Every requisite of a catalog belongs to every element of it: there are no requisites that belong to one type of item alone, as the additional attributes by a kind of item in 1C:Enterprise configurations do. Which requisites an element fills is the application's business, and an element that has no use for one leaves it empty. In 1C:Enterprise those attributes are made by the Properties subsystem of the standard library, not by the platform.
- The parent and the owner of an element, the recorder of a set of a register which declares its kinds, and a reference where the store checks them, are checked by the library alone: the tables have no foreign keys, and the application's own SQL can write what the library refuses. A reference is typed to its catalog or to its document kind and is checked on a write when the application turns the check on; a `Guid` is never checked. A reference names one table: there is no composite type which names one of several, as 1C:Enterprise has, and an application gives a requisite to each. A delete does not look at what refers to an element or a document, as a delete from code does not in 1C:Enterprise: the references stay, and `UsedByAsync` answers them, for the application to decide. In 1C:Enterprise the deletion of the marked objects checks where an object is used.
- The owner of an element cannot change while something under it has another owner: what is under a parent has the owner of the parent, and 1C:Enterprise does not carry a new owner down to what is under it. Move what is under it out first.
- There is no pessimistic lock of an element, no lock of a form: the version is checked by a write alone. An application that needs one holds a transaction with `SELECT … FOR UPDATE`.
- A condition is a lambda over the fields of the record, and a `having` a lambda over the columns of a virtual table. A query is typed calls over the elements of one catalog or over the documents of one document kind: conditions, an order and a page. It is not a language of text, as the query language of 1C:Enterprise is: there are no joins, no grouping and no query over the virtual tables.
- A virtual table groups by all the dimensions, or by those a `grouping` names; 1C:Enterprise needs a query over the virtual table for a part of them.
- `BalanceAndTurnoversAsync` is not split by recorder: only as a whole or by intervals.
- The ordinary .NET runtime only: the mapping of rows and the translation of conditions rely on reflection and expression trees; NativeAOT and trimming are not supported.

## Testing

```bash
dotnet test
```

The unit tests need no database. The integration tests need a PostgreSQL server, in one of two ways:

- Docker: Testcontainers starts `postgres:18`.
- A server that already runs: set `INFOBASE_TEST_CONNECTION_STRING` (a CI service, an embedded instance). The tests create the schemas `reg`, `cat` and `doc` in it, as they do with Testcontainers, so the server must be a disposable one.
- With neither, the integration tests are skipped.

The `NpgsqlVersion` property picks the Npgsql version for the tests, for example `dotnet test -p:NpgsqlVersion=11.0.0`.

## Project Layout

```
src/Infobase/                     the library: what every kind of object shares, and one folder per area
src/Infobase/Metadata/            the model of the store
src/Infobase/Registers/           the registers
src/Infobase/Catalogs/            the catalogs
src/Infobase/Documents/           the documents
tests/Infobase.Tests/             unit tests: the model, the SQL, the translation of conditions, the rounding of periods
tests/Infobase.IntegrationTests/  against a real PostgreSQL
CONTEXT.md, docs/adr/             the language of the domain, and the decisions that are hard to reverse
```

The [Wiki](#documentation) is a repository of its own, `infobase.wiki`.

## License

[MIT](LICENSE)

## Roadmap

1. An extension for `Microsoft.Extensions.DependencyInjection`.
2. Documents, the rest of them: tabular sections, a journal of documents, sequences and numerators, operational posting, and a set of documents written in one statement.
3. Queries: the rest of them. A query over the elements of one catalog or over the documents of one document kind is here, as typed calls; over the virtual tables, joined with catalogs and grouped as the application asks is to come, with an index on a field where a condition reads often.
