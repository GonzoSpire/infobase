# The version of an element as the xmin of its row

An element is not written over what another session wrote meanwhile, as the optimistic lock of 1C:Enterprise keeps it. Every reader of a catalog answers the version of an element, and an update requires it: the element is written only while its row carries the version it was read with. The version is the system column `xmin` of PostgreSQL, the number of the transaction that wrote the row last; the library adds no column of its own.

## Considered Options

- The system column `xmin` (chosen): it changes with every write to a row, by the library or by the application's own SQL; it asks nothing of a store that exists, as there is no column to add; and a row deleted and inserted again under the same id is told from the one that was read. A freeze replaces it on a row that has stayed unchanged for long, so an update of an element read before the freeze is refused as changed: that fails closed, and a read mends it. Its number turns around after four billion transactions, and an update is mistaken for one whose row did not change only when exactly that many transactions separate the reading from the writing, which does not happen inside the time an element is edited.
- A column of the library that every update counts up, as 1C:Enterprise keeps a data version: plain to read and independent of PostgreSQL; but it is a column of every table, which a store that exists never gets, as nothing alters a table; and a write of the application's own SQL would change a row without changing its version, unless a trigger stood on every table.
- A pessimistic lock, as a form of 1C:Enterprise holds an object: no version to carry; but the lock lives as long as the form is open, a minute or an hour, which in PostgreSQL is a transaction held open or an advisory lock on one connection. An application that wants it has it already: `SELECT … FOR UPDATE` in the transaction of the session.
- No version, as it was until now: nothing to read and nothing to refuse; but a second session wrote its element over the change of the first, and an object built by hand from an id reset every column the application had not set, as an update writes the whole element.

## Consequences

- Every reader of a catalog answers the version, and `Version` stands on `CatalogElement`. An element that was not read carries none.
- `InsertAsync` sets the version on the element it wrote, so that the element can be changed right after it is inserted.
- `UpdateAsync` refuses an element without a version: an element is read before it is changed. An update by the id alone is the application's own SQL.
- `DeleteAsync` and `SetDeletionMarkAsync` overwrite nothing, so they take the version when the application gives it and refuse the same way then.
- A refused update says whether the element is gone or was changed since it was read: the application reads it again and repeats its change.
- The registers are not versioned: a record set replaces by key, as before.
