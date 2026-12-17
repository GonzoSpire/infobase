# Infobase

The kernel of a business application on .NET and PostgreSQL with the semantics of 1C:Enterprise. It holds the registers, the catalogs and the documents of an application: the description of their objects and their data.

## Language

### The store

**Infobase**:
The data of one application together with the description of its objects, as 1C:Enterprise calls it: the registers, the catalogs and the documents of the application.

**Store**:
`InfobaseStore`: one for the application, the owner of its model, of its SQL and of its zone.

**Session**:
`InfobaseSession`: one connection, through which records are written and read.

**Model**:
`InfobaseModel`: the registers, the catalogs and the document kinds of a store.

**Zone**:
The time zone of a store as PostgreSQL keeps it, `RegisterZone`: the rules of the zone, which the store reads from the server once, by itself before the first period is rounded or by `ReadTimeZoneAsync`. A period is rounded in the zone, and every interval is cut in it, by that one set of rules: the `TimeZoneInfo` given to `WithTimeZone` names the zone and says nothing of how it reads.
_Avoid_: Time zone data, tzdata, the zone of .NET

**Tenant**:
A part of a store that holds the rows of one customer of the application. On behalf of one tenant the rows of another are neither seen nor changed.
_Avoid_: Organization, company, account

### Registers

**Register**:
One table in the schema `reg` that stores the records of one record class. Its kind is information, or accumulation: a balance register or a turnover register.

**Record**:
An object of the record class: a class marked with `[InformationRegister]` or `[AccumulationRegister]` that inherits `InformationRecord` or `AccumulationRecord`.

**Record set**:
`RegisterSet<T>`: the records of one register written in one call, like a record set of 1C:Enterprise.

**Recorder**:
The document that owns the records of a register subordinate to it, by its `Id`: the document that wrote them. A register declares in `Recorders` the document kinds which may write it, and one that declares none takes any id.

**Dimension**:
A part of the key of a record, marked `[Dimension]`. The virtual tables group by all the dimensions, or by those of a grouping.

**Resource**:
The value that balances and turnovers are calculated for, marked `[Resource]`.

**Requisite**:
Additional data of an element of a catalog, of a document or of a record of a register, beyond its standard attributes; it takes no part in calculations. A requisite belongs to the catalog or to the document kind as a whole, never to a part of its elements or of its documents alone: one that has no use for it leaves it empty.
_Avoid_: Attribute, extension, additional attribute

**Period**:
The `Period` of a record: a `DateTimeOffset`, rounded down, in the zone of the store, to the periodicity of its register when the record is written. A record of a periodic register is not written without one. An accumulation register gives the `Period` of its set to all its records; an information register takes no period on its set.

**Moment, boundary**:
The point of time a slice or a balance is built on, a `RegisterMoment`. `At` is a moment, which includes the records of that period; `StartOf` is a boundary, which leaves them after it.

**Movement**:
A record a document puts in a register: the movements of a document are the records it put in the registers, in every register its kind is a recorder of, and the movements of a register are the records its recorders put in it. The `Movement` of a record of a balance register is its income (`1`) or its expense (`2`): what a movement of a balance register adds or takes away.

**Balance, turnover**:
The sum of the incomes minus the expenses up to a moment; the income and the expense of a period, the plain sum for a turnover register.

**Filter**:
The lambda of a record set, `RegisterSet<T>.Filter`: it deletes records before the write. Not a condition.

### Virtual tables

**Virtual table**:
A read of the library that aggregates records: a slice, `Balance`, `Turnovers`, `BalanceAndTurnovers`.

**Slice**:
The last or the first record of a combination of dimensions: `SliceLast`, `SliceFirst`.

**Condition**:
The typed lambda of a virtual table, of a reader of a catalog or of a document kind or of a query, `Expression<Func<T, bool>>`. In a virtual table it selects the records before they are summed; in a catalog or a document kind it selects the rows that are answered. A query takes one condition per `Where`, and joins them by `AND`.

**Grouping**:
The lambda that names the dimensions a virtual table groups by, `Expression<Func<T, object?>>`: a dimension, `x => x.Warehouse`, or an object of dimensions, `x => new { x.Warehouse, x.Kind }`. Without one, all the dimensions.

**Having**:
The typed lambda over the columns a virtual table answers: it selects the rows after they are summed. Not a condition.

**Totals**:
The balance of a balance register at the start of an interval, per combination of dimensions, kept in the table `<name>_totals`.

**Horizon**:
The latest start of an interval the totals of a register cover: the start of the interval after the current one.

**Recalculation**:
`RecalculateTotalsAsync`: the totals of a register built again from its movements.

### Catalogs

**Catalog**:
One table in the schema `cat` that stores the elements of one element class: a class marked with `[Catalog]` that inherits `CatalogElement`.

**Element**:
An object of the element class, with its standard attributes and its requisites. An item, in the English interface of 1C.

**Group**:
An element with `IsGroup` = true, a folder in the English interface of 1C. Only a catalog with the hierarchy `GroupsAndElements` has them, and there only a group can be a parent.

**Parent**:
The `Parent` of an element: a group in a hierarchy of groups and elements, an element in a hierarchy of elements, and null at the root. In an owned catalog a parent has the owner of the element under it.

**Owner**:
The catalog whose elements own the elements of an owned catalog: the `Owner` of its attribute.

**Owned catalog**:
A catalog with an owner. It has one, and every element and group of it has an owner.

**Predefined element**:
An element declared in the element class, by a static property marked `[Predefined]` whose name it is known by. `EnsureCreatedAsync` and `WritePredefinedAsync` write the ones that are absent, and `GetPredefinedAsync` reads one by its name. It is written, updated and read like any other element. A declaration changes nothing of one that is stored, and the library neither deletes one nor marks it for deletion.
_Avoid_: System element, fixed element, preset, seed

**Declaration**:
The static property of an element class marked `[Predefined]`: the predefined element as an insert takes it, and the names of its parent and of its owner among the predefined elements. It is read once, when the store is built, and it is checked there as an insert checks an element.

**Code, description**:
The `Code` and the `Description` of an element: strings of at most `CodeLength` and `DescriptionLength` characters, and a length of zero means the catalog has none. In a catalog with a code every element has one, given by the application or by the autonumbering of the catalog; a group may have none where there is no autonumbering, and when it has one it is unique in the code series like the code of an element. A code is a string, and the library writes it as it is given: there is no numeric code, `9` and `00000000009` are two codes, and an application that keeps a number in a code writes it in all its digits.

**Code series**:
The scope in which the codes of a catalog are unique, `CodeSeries`: the whole catalog, the owner or the parent. `None`: they are not checked.

**Autonumbering**:
The giving of a code by the library to an element of a catalog with `Autonumbering` written without one, a group too: the prefix of the element and the next number of its code series. As in 1C:Enterprise, the next number is read from the codes stored, one more than the greatest number among them, and nothing is kept apart from the elements: a code given by hand that has a number moves the numbering past it, and a transaction that is rolled back gives its number back. A code of another form has no number, and the numbering takes no account of it.
_Avoid_: Counter, sequence

**Number**:
The digits of a code or of the number of a document after its prefix, in a value as long as the code of the catalog or as the number of the document kind and of digits alone after the prefix, which is the form the autonumbering and the numbering write. A number given by autonumbering or by the numbering is one more than the greatest number stored under the prefix in the code series or in the period of the number, or given in the same write. A code or a number of another form has no number.

**Prefix**:
The `CodePrefix` of an element and the `NumberPrefix` of a document: what stands before the number of the code or of the document number given by autonumbering or by the numbering. Null by default, and then the number fills the code or the number. Only an insert into a catalog with autonumbering or into a document kind with numbers reads it.

**Deletion mark**:
The `DeletionMark` of an element, set and cleared by `SetDeletionMarkAsync` for the element, everything under it and the elements of the catalogs owned by it and by everything under it. A marked element is read like any other. A predefined element is never marked, and neither is an element whose mark would reach one. The `DeletionMark` of a document is set for the document alone, and setting it takes its movements from the registers and clears `Posted`, as the standard mark of 1C:Enterprise does, `SetDeletionMark()`; clearing it brings nothing back. A marked document is read and updated like any other, and is not posted.

**Version**:
The `Version` of an element or of a document: what tells it as it was read from the same element or document changed since. It is read with the element or the document, set by an insert and an update, and required by an update: a write refuses one whose stored row is of another version, as the optimistic lock of 1C:Enterprise does.

**Move**:
`MoveAsync`: the giving of another parent to an element of a hierarchical catalog, or of the root. The element alone is written, by its id, and everything under it goes with it without a write of its own, as in 1C:Enterprise: what is under it keeps its parent and the version of its row. Nothing else of the element is written, and the code of the element stays as it is.

**Set of elements**:
The elements of one catalog written, updated or deleted in one call, `InsertManyAsync`, `UpdateManyAsync` or `DeleteManyAsync`: one statement, and written as a whole. One element refused refuses the set, and nothing is written. The elements of a set do not refer to one another: the parent of an element of a set is stored before the set is written, and so is an element that a reference of the set names.
_Avoid_: Batch, bulk write

**Refused element**:
An element of a set that fails a check, with the reason: the sentence the write of that element alone would be refused with. The refused elements of a set are the `Refused` of the `CatalogWriteException` it throws.

**Page**:
A part of the rows a reader or a query of a catalog or of a document kind answers, asked by an offset and a limit: the rows from the `offset`-th on, at most `limit` of them, in the order of the reader or of the query and after the conditions. A page is a place in that order, not a set of rows: one written before that place shifts the rows of the page read next. No reader counts the rows; a query does, by `CountAsync`, whatever its order and its page.

**Offset, limit**:
The two numbers a page is asked by. The offset says how many rows are left out before the first one answered, zero by default; the limit says how many are answered at most, and null, the default, answers every row. A negative one is refused before the database is touched.

### Documents

**Document**:
An object of the document class, with its standard attributes and its requisites: a document of 1C:Enterprise, written on its own or posted together with its movements.

**Document kind**:
One table in the schema `doc` that stores the documents of one document class: a class marked with `[Document]` that inherits `Document`. The registers which declare the kind in `Recorders` are written by its documents.
_Avoid_: Document type, document table

**Date**:
The `Date` of a document: a `DateTimeOffset` to a second, which a write truncates; a document is not written without one. It is written as it is given, and a record set of the posting which names no period takes it for its period.

**Document number**:
The `Number` of a document: a string of at most `NumberLength` characters, unique within its period, given by the application or by the numbering of its kind. A length of zero means the kind has no numbers.
_Avoid_: Code

**Numbering**:
The giving of a number by the library to a document written without one, in a kind with numbers: the prefix of the document and the next number of its period, read from the numbers stored, as the autonumbering of a code does.
_Avoid_: Counter, sequence

**Period of a number**:
The span the `NumberPeriodicity` of a document kind cuts from the `Date` of a document, in the zone of the store: `NonPeriodic`, a day, a month, a quarter or a year. The numbers of a kind are unique and numbered within it.

**Posting**:
`PostAsync`, which writes a `Posting`: a document together with the record sets it puts in the registers, in one transaction, and sets `Posted` on it. Only a register which declares the document kind takes a set of the posting.

**Unposting**:
`UnpostAsync`: the movements of the document go from every register which declares its kind, and `Posted` is cleared. It posts nothing again.

**Posted**:
The `Posted` of a document, the library's alone: posting sets it, and unposting and a deletion mark clear it. An insert stores false whatever the object says, and an update never touches it.
_Avoid_: Conducted, processed

### Queries

**Query**:
`InfobaseQuery<T>`, which `Query<T>()` of a session answers over the elements of a catalog or over the documents of a document kind: conditions, an order and a page, composed call by call, and each call answers a query of its own. A last call builds the statement and answers the rows, the first row or the count. Nothing is filtered by default: a marked element or document is answered like any other. The readers of a fixed shape, a hierarchy, an owner or a search by code or by number, stand beside it.

**Order**:
The keys a query sorts by, each a stored field of the element or of the document, from the smallest or from the greatest: `OrderBy` or `OrderByDescending`, then `ThenBy` or `ThenByDescending`. The `Id` ends every order, so that no tie repeats or loses a row between two pages. A query which names no key answers in the order of the catalog or of the document kind.

### References

**Reference**:
A field of a record class, of an element class or of a document class whose type is `Ref<TElement>`, with the element class of a catalog of the store or the document class of a document kind of it: it names an element of that catalog or a document of that kind, by its id. A reference names one catalog or one document kind, never one of several: an application that needs either of two gives a requisite to each. A dimension and a requisite can be a reference, and a resource cannot. The parent and the owner of an element are not references: the library always checks them. A property of the type `Guid` is not a reference either, and nothing checks it.
_Avoid_: Foreign key, link, pointer

**Empty reference**:
A reference that names no element and no document: `Ref<TElement>.Empty`, which a `Guid.Empty` gives, and a NULL. It passes the check of references, and nothing is referred to through it.

**Check of references**:
The setting of the store, `WithReferenceChecks`: a write is refused when a reference names an element or a document that is not stored, and when the recorder of a set of a register which declares its recorders is no stored document of a declared kind. It is off by default, and then a reference is a `Guid` to the library and no statement changes. A delete of an element never looks at what refers to it, with the check on or off; a delete of a document takes its movements along.
_Avoid_: Foreign key, integrity constraint, cascade

**Use**:
A field of a register, of a catalog or of a document kind that holds the id of an element or of a document, and the recorder of a register which declares the document kind: the element or the document is used through it. `UsedByAsync` answers one use per field that holds the id, with how many records, elements or documents, as `FindByRef` does in 1C:Enterprise.
_Avoid_: Dependency, usage record

### Migrations

**Migration**:
A change that brings the tables of an existing store to its model. The migrations a store needs are read from its tables alone: nothing records what a store used to be, and what the tables do not show is the application's.
_Avoid_: Update, restructuring, reformation, schema sync

**Plan**:
The migrations a store needs, as its tables tell: the steps the library makes and what it leaves to the application.
_Avoid_: Script, diff

**Step**:
One migration the library makes, with its SQL. The library adds and rebuilds by itself; a step that loses values is destructive.

**Destructive step**:
A step that loses part of the values: a column of a field the model no longer names, a narrowed key, a change of a type whose conversion loses. The plan names it; `MigrateAsync` makes it only when the application asks.
_Avoid_: Dangerous, dropping, cascade

**Left to the application**:
A difference the plan names and makes nothing of: what the library cannot make without a risk to the data, what it cannot tell is its own, or what it will not decide for the application.
_Avoid_: Warning, refusal, pending

**Former name**:
The name a table or a column had in a store before its class or its field was renamed. `RenamedFrom` on the attribute tells it, as the plan cannot tell a rename from something removed and something added.
_Avoid_: Old name, previous name
