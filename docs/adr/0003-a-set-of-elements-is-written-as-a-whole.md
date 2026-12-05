# A set of elements is written as a whole

An element of a catalog was written one per call: a statement and a round trip per element, and a catalog filled from a file paid a round trip per row. A set of elements is now written, updated or deleted in one call and one statement: `InsertManyAsync`, `UpdateManyAsync` and `DeleteManyAsync`. The set is written as a whole, and its elements do not refer to one another.

## Considered Options

- Written as a whole, the elements that fail a check named (chosen): as a record set is refused for a double key, a set of elements is refused when one element fails a check, and nothing is written, in the transaction of the caller as elsewhere. The exception names every element that fails a check with its reason, which the write of that element alone would be refused with. A write that skips what is refused is built on it in two calls: the first names the elements, the second writes the rest.
- Reported apart: the elements that pass are written and the refused ones come back as a return value. One call loads what can be loaded; but the reverse cannot be built on it, as nothing would tell what a set refuses without writing, and a write would succeed in part, which no write of the library does.
- Rows that refer to one another, a group and the elements under it in one call: the insert would place the rows of the set recursively in its statement, and the update would check the parent and the owner against the tree as the set leaves it. It would be one call for a file of several levels; but it is more SQL, more checks and more sharp edges, and a file is loaded by one call per level as it is. Left for a change of its own, if it is wanted.
- A class of a set, as `RegisterSet<T>`: a record set carries a recorder, a period and a filter, which its records share. The elements of a set share nothing but the set, so the methods take the elements.
- One parameter per value, as the insert of a record set builds its rows: a statement takes 65535 parameters, so a large set would be split into statements, and a set split in several statements is not written as a whole in a transaction of the caller. One array per column takes any number of rows in one statement.
- A savepoint around the write, to undo it in the transaction of the caller: the library would roll back a part of a transaction it does not own. The statement needs none: it raises no error when it refuses a row, and it writes only when every row passes.

## Consequences

- A set is one statement: its rows come from one array parameter per column, the checks of every row stand in the statement, and the write stands on all of them passing. Nothing is written when one fails, and no error of PostgreSQL aborts the transaction.
- `CatalogWriteException` carries the elements that fail a check, each with the reason of the write of one element. An element that passes its checks and is not written because the set is refused is not among them.
- An id or a code that is stored already is a check of the statement of a set, with its reason. For one element it stays the exception of PostgreSQL, which aborts a transaction; for a set only another session storing one while the set is being written still answers that exception.
- The parent of an element of a set is stored before the set is written, and an element of the set is refused as a parent. A file is loaded by one call per level of its hierarchy.
- An update of a set looks for the parent of each element among its ancestors in the tree as the set would leave it, as two moves that pass alone can make a cycle together. The walk takes the cycle clause of PostgreSQL 18 over two columns.
- A set refused by what its elements are, an empty code, a code or a description too long, a double id, a double code or a parent of the set, is refused before the database is touched, by the same exception.
- The statements of one element are what they were, to the letter.
