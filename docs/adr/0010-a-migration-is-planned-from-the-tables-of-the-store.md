# A migration is planned from the tables of the store

`EnsureCreatedAsync` creates what is absent and alters nothing, so a change of a record class or of an element class left its table behind: a new field was refused by every statement with `42703` until the application wrote the `ALTER TABLE` by hand, a renamed field fell with nothing to tell it from something removed and something added, and the unique index of a code stayed whole on a store made before the partial form. The plan answers it. The store reads the tables of its model from the catalogs of PostgreSQL, `PlanAsync` answers the difference to the model as steps, and `MigrateAsync` makes them in one transaction under an advisory lock. `MigrateAsync` makes every step that keeps every value by itself and a destructive step only when the application asks in the call: the confirmation of 1C:Enterprise is its dialog, here it is the ask. Nothing records what the store used to be: the tables of the store are its stored configuration, as the codes stored are the counter of the autonumbering.

## Considered Options

- The tables of the store (chosen): the difference is read where the truth is, and what the application changed by hand is seen. What the tables cannot tell is named by the attribute: `RenamedFrom` names the former name of a table and of a column.
- A snapshot of the model in the repository and versioned scripts, as an ORM keeps: the assembly of today cannot read the model of yesterday, so the library would carry a second description of the model kept in step with the first.
- A snapshot of the model in the database, as 1C:Enterprise keeps the configuration of the database: it would know exactly which table and column is its own, but it is a table of the library in every store, a second truth beside the tables themselves, and a store made before it has none.
- `MigrateAsync` makes everything: a destructive step would lose values the application never agreed to lose.
- Nothing destructive: the column of a removed field stayed forever, where 1C:Enterprise takes it with the data after a warning, and every removal went by the SQL of the application.

## Consequences

- `EnsureCreatedAsync` stays what it is. The plan is the whole difference: it creates what is absent, as the script does, changes what differs, and writes the predefined elements that are absent, as the store that keeps no tenants writes them.
- A step keeps every value: the library adds a column, rebuilds a key and the indexes it owns, and changes a type only where every value of the old type is a value of the new one unchanged. An old row takes the zero of its type where the property is a value type that is not nullable or a reference, and a NULL where it is a string or nullable.
- A destructive step is named by the plan and made only when the application asks: a column the model no longer names, a narrowed key, a conversion that loses, the code of a catalog that stops having one. Each stands under its own savepoint, PostgreSQL refusing one on the data names it undone, and `MigrateAsync` answers the plan with what became of every step.
- The library sets no `lock_timeout`: the connection string of the store decides how long a migration waits for a long transaction, and the documentation says what an `ALTER TABLE` waits behind.
- The differences from 1C:Enterprise: the table of a removed catalog or register is never dropped, because nothing tells it from a table of another store on a shared database; a rename is declared where the identity of a requisite is internal to the platform; the recalculation of the totals is run by the application; and a conversion without one meaning in SQL, `text` to `numeric`, is left to the application, where the platform empties what does not fit.
- The structure is all the plan sees: the periodicity of the totals and of the records, the autonumbering, the check of the references and the time zone are stored nowhere and named by nobody.
- Tenants are not changed by a plan: the column of the tenant is never added to a table that exists, and the rows of a store that stops keeping tenants belong to no tenant the library can name.
- The steps are SQL of identifiers alone, like the script: no value of an application stands in a plan, and the plan of a store that keeps tenants is built without seeing a row, behind the row-level security of every table.
